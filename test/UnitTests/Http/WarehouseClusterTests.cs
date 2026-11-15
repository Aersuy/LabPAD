using DataWarehouse.Infrastructure;
using http_contracts.Client;
using http_contracts.Contracts;
using ReverseProxy.Configuration;
using ReverseProxy.Metrics;
using System.Net.Http.Json;

namespace UnitTests.Http
{
    // Routes the proxy requests to whichever in-process warehouse node owns the
    // authority, so the real proxy runs in front of real warehouse nodes.
    public sealed class ClusterRoutingHandler : HttpMessageHandler
    {
        private readonly Dictionary<string, HttpMessageInvoker> _nodes = new(StringComparer.OrdinalIgnoreCase);

        public void Route(string authority, HttpMessageHandler handler) =>
            _nodes[authority] = new HttpMessageInvoker(handler);

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string authority = request.RequestUri!.Authority;
            if (!_nodes.TryGetValue(authority, out HttpMessageInvoker? node))
            {
                throw new HttpRequestException($"No warehouse node at {authority}");
            }
            return node.SendAsync(request, cancellationToken);
        }
    }

    // The whole part 3 system: clients talk only to the proxy, which spreads the
    // requests over interchangeable warehouse nodes that share one store.
    public class WarehouseClusterTests : IAsyncLifetime
    {
        private const string Subject = "news";

        private string _dbPath = string.Empty;
        private WarehouseServerFixture _first = null!;
        private WarehouseServerFixture _second = null!;
        private ClusterRoutingHandler _routing = null!;

        public async Task InitializeAsync()
        {
            _dbPath = Path.Combine(Path.GetTempPath(), $"cluster-test-{Guid.NewGuid():N}.db");
            _first = await WarehouseServerFixture.StartAsync("dw-1", _dbPath);
            _second = await WarehouseServerFixture.StartAsync("dw-2", _dbPath);
            _routing = new ClusterRoutingHandler();
            _routing.Route("dw-1:7001", _first.Handler);
            _routing.Route("dw-2:7001", _second.Handler);
        }

        public async Task DisposeAsync()
        {
            await _first.DisposeAsync();
            await _second.DisposeAsync();
            WarehouseServerFixture.DeleteDatabase(_dbPath);
        }

        private Task<ProxyServerFixture> StartProxyAsync(ProxyPipelineBuilder? builder = null)
        {
            ProxySettings settings = (builder ?? new ProxyPipelineBuilder())
                .WithUpstreams("dw-1", "dw-2")
                .BuildSettings();
            return ProxyServerFixture.StartAsync(settings, _routing, TimeProvider.System);
        }

        private static MessageResource NewMessage(string content) => new()
        {
            MessageId = Guid.CreateVersion7().ToString(),
            SenderId = Guid.CreateVersion7().ToString(),
            TimeStamp = DateTime.UtcNow,
            Version = 1,
            Subjects = [Subject],
            Content = content,
        };

        // Any node can answer any request: the store is shared, so which node the
        // proxy picked is invisible to the client.
        [Fact]
        public async Task AMessageWrittenThroughTheProxyIsReadableThroughTheProxy()
        {
            await using ProxyServerFixture proxy = await StartProxyAsync();
            WarehouseClient client = proxy.TypedClient();
            MessageResource message = NewMessage("hello");

            await client.PutMessageAsync(message, default);
            MessageResource? read = await client.GetMessageAsync(Guid.Parse(message.MessageId), default);

            Assert.Equal("hello", read!.Content);
        }

        [Fact]
        public async Task TheNodeThatStoredAMessageIsNotTheOnlyOneThatCanServeIt()
        {
            MessageResource message = NewMessage("hello");
            await _first.TypedClient().PutMessageAsync(message, default);

            MessageResource? fromOtherNode = await _second.TypedClient()
                .GetMessageAsync(Guid.Parse(message.MessageId), default);

            Assert.Equal("hello", fromOtherNode!.Content);
        }

        [Fact]
        public async Task TheProxyNamesTheNodeThatAnsweredAndWhetherItWasCached()
        {
            await using ProxyServerFixture proxy = await StartProxyAsync();
            MessageResource message = NewMessage("hello");
            await proxy.TypedClient().PutMessageAsync(message, default);

            HttpResponseMessage first = await proxy.Client.GetAsync($"/messages/{message.MessageId}");
            HttpResponseMessage second = await proxy.Client.GetAsync($"/messages/{message.MessageId}");

            Assert.Contains(Header(first, "X-Proxy-Upstream"), new[] { "dw-1", "dw-2" });
            Assert.Equal("MISS", Header(first, "X-Proxy-Cache"));
            Assert.Equal("HIT", Header(second, "X-Proxy-Cache"));
        }

        [Fact]
        public async Task TheProxySpreadsTheWritesOverBothNodes()
        {
            await using ProxyServerFixture proxy = await StartProxyAsync();
            WarehouseClient client = proxy.TypedClient();

            for (int index = 0; index < 4; index++)
            {
                await client.PutMessageAsync(NewMessage($"message {index}"), default);
            }

            ProxyMetricsResource report = await proxy.Reporter.ReportAsync();
            Assert.All(report.Upstreams, upstream => Assert.True(upstream.Successes > 0));
        }

        // The full delivery loop through the proxy, with the deliveries pulled through
        // the load balancer rather than from a fixed node.
        [Fact]
        public async Task TheDeliveryLoopWorksThroughTheProxy()
        {
            await using ProxyServerFixture proxy = await StartProxyAsync();
            WarehouseClient client = proxy.TypedClient();
            await client.PutSubscriptionAsync("alice", [Subject], default);
            MessageResource message = NewMessage("hello");
            await client.PutMessageAsync(message, default);

            DeliveryBatchResource batch = await client.PullDeliveriesAsync("alice", 10, default);
            AckResultResource acknowledged = await client.AcknowledgeAsync(
                "alice", Guid.Parse(message.MessageId), default);

            Assert.Equal("hello", Assert.Single(batch.Items).Message.Content);
            Assert.True(acknowledged.Recorded);
        }

        [Fact]
        public async Task ARepeatedReadIsAnsweredByTheProxyWithoutTouchingAWarehouse()
        {
            await using ProxyServerFixture proxy = await StartProxyAsync();
            WarehouseClient client = proxy.TypedClient();
            await client.PutMessageAsync(NewMessage("hello"), default);

            await client.GetMessagesAsync(Subject, 0, 10, default);
            await client.GetMessagesAsync(Subject, 0, 10, default);

            Assert.Equal(1, (await proxy.Reporter.ReportAsync()).CacheHits);
        }

        // Writing must not leave a stale page in the cache.
        [Fact]
        public async Task AReadAfterAWriteSeesTheNewMessage()
        {
            await using ProxyServerFixture proxy = await StartProxyAsync();
            WarehouseClient client = proxy.TypedClient();
            await client.PutMessageAsync(NewMessage("first"), default);
            MessagePageResource before = await client.GetMessagesAsync(Subject, 0, 10, default);

            await client.PutMessageAsync(NewMessage("second"), default);
            MessagePageResource after = await client.GetMessagesAsync(Subject, 0, 10, default);

            Assert.Equal(1, before.Total);
            Assert.Equal(2, after.Total);
        }

        [Fact]
        public async Task TheProxyServesItsOwnMetrics()
        {
            await using ProxyServerFixture proxy = await StartProxyAsync();
            await proxy.TypedClient().GetMessagesAsync(Subject, 0, 10, default);

            ProxyMetricsResource? metrics = await proxy.Client.GetFromJsonAsync<ProxyMetricsResource>("/metrics");

            Assert.NotNull(metrics);
            Assert.True(metrics!.TotalRequests > 0);
            Assert.Equal(2, metrics.Upstreams.Count);
            Assert.True(metrics.EndToEnd.Count > 0);
        }

        // The critical scenario: one node becomes unavailable under load and the
        // clients keep being served by the other one.
        [Fact]
        public async Task ClientsKeepBeingServedWhenOneNodeGoesDown()
        {
            await using ProxyServerFixture proxy = await StartProxyAsync(
                new ProxyPipelineBuilder().With("PROXY_BREAKER_FAILURES", "2"));
            WarehouseClient client = proxy.TypedClient();
            _first.Faults.Set(FaultSettings.Create(0, 100));

            for (int index = 0; index < 6; index++)
            {
                await client.PutMessageAsync(NewMessage($"message {index}"), default);
            }

            Assert.Equal(6, (await client.GetMessagesAsync(Subject, 0, 10, default)).Total);
            Assert.True(proxy.Metrics.Read(ProxyEvent.Retry) > 0);
            Assert.True(proxy.Metrics.Read(ProxyEvent.BreakerShortCircuit) > 0);
        }

        // A node that answers too slowly is abandoned on the attempt timeout, so the
        // client waits for the timeout and not for the slow node.
        [Fact]
        public async Task ASlowNodeIsAbandonedInFavourOfTheHealthyOne()
        {
            await using ProxyServerFixture proxy = await StartProxyAsync(
                new ProxyPipelineBuilder().With("PROXY_UPSTREAM_TIMEOUT_MS", "200"));
            WarehouseClient client = proxy.TypedClient();
            _first.Faults.Set(FaultSettings.Create(3000, 0));

            MessageResource message = NewMessage("hello");
            await client.PutMessageAsync(message, default);

            Assert.Equal("hello", (await client.GetMessageAsync(Guid.Parse(message.MessageId), default))!.Content);
            Assert.True(proxy.Metrics.Read(ProxyEvent.UpstreamFailure) > 0);
        }

        [Fact]
        public async Task AWarehouseNodeStaysReachableThroughTheProxyForItsOwnPaths()
        {
            await using ProxyServerFixture proxy = await StartProxyAsync();

            HealthResource? health = await proxy.Client.GetFromJsonAsync<HealthResource>("/health");

            Assert.Equal("ok", health!.Status);
            Assert.Contains(health.Node, new[] { "dw-1", "dw-2" });
        }

        [Fact]
        public async Task AValidationErrorFromTheWarehouseReachesTheClientUnchanged()
        {
            await using ProxyServerFixture proxy = await StartProxyAsync();
            MessageResource message = NewMessage("hello");
            message.Subjects = [];

            WarehouseRequestException error = await Assert.ThrowsAsync<WarehouseRequestException>(
                () => proxy.TypedClient().PutMessageAsync(message, default));

            Assert.Equal(400, error.StatusCode);
            Assert.False(error.IsRetryable);
        }

        // The client asks the proxy for XML and the proxy passes the negotiation on.
        [Fact]
        public async Task TheRepresentationChoiceSurvivesTheProxy()
        {
            await using ProxyServerFixture proxy = await StartProxyAsync();
            WarehouseClient client = proxy.TypedClient(WarehouseFormat.Xml);
            MessageResource message = NewMessage("hello");

            await client.PutMessageAsync(message, default);
            MessageResource? read = await client.GetMessageAsync(Guid.Parse(message.MessageId), default);

            Assert.Equal("hello", read!.Content);
        }

        private static string Header(HttpResponseMessage reply, string name) =>
            reply.Headers.TryGetValues(name, out IEnumerable<string>? values)
                ? values.First()
                : string.Empty;
    }
}
