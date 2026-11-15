using http_contracts.Contracts;
using ReverseProxy.Metrics;
using ReverseProxy.Pipeline;
using ReverseProxy.Resilience;
using System.Text;

namespace UnitTests.Http
{
    // The proxy pipeline against stubbed warehouse nodes: load balancing, caching and
    // the policies that keep the degradation controlled when a node misbehaves.
    public class ProxyPipelineTests
    {
        // A safe read outside the cache allowlist, so it is the path to use when a test
        // needs every request to reach an upstream and be retried like any read.
        // (Pulling deliveries is not cached either, but it leases: see the pull tests.)
        private const string UncachedPath = "/health";
        private const string DeliveryPullPath = "/subscriptions/alice/deliveries";
        private const string CachedPath = "/messages";

        private static string Body(ProxyResponse response) => Encoding.UTF8.GetString(response.Body);

        [Fact]
        public async Task ARequestIsForwardedUnchangedAndTheReplyComesBack()
        {
            using ProxyHarness proxy = new ProxyPipelineBuilder().Build();
            proxy.Handler.Respond("dw-1:7001", UpstreamBehavior.Ok("""{"items":[]}"""));

            ProxyResponse response = await proxy.GetAsync(UncachedPath, "limit=5");

            Assert.Equal(200, response.StatusCode);
            Assert.Equal("""{"items":[]}""", Body(response));
            Assert.Contains("dw-1:7001 GET /health?limit=5", proxy.Handler.Calls);
        }

        [Fact]
        public async Task TheAnsweringNodeIsReportedSoTheRoutingStaysObservable()
        {
            using ProxyHarness proxy = new ProxyPipelineBuilder().WithUpstreams("dw-1").Build();

            ProxyResponse response = await proxy.GetAsync(UncachedPath);

            Assert.Equal("dw-1", response.UpstreamName);
            Assert.False(response.FromCache);
        }

        [Fact]
        public async Task ConsecutiveRequestsAreSpreadOverTheNodesInRoundRobin()
        {
            using ProxyHarness proxy = new ProxyPipelineBuilder().WithUpstreams("dw-1", "dw-2", "dw-3").Build();

            for (int request = 0; request < 6; request++)
            {
                await proxy.GetAsync(UncachedPath);
            }

            Assert.Equal(2, proxy.Handler.CallsTo("dw-1:7001"));
            Assert.Equal(2, proxy.Handler.CallsTo("dw-2:7001"));
            Assert.Equal(2, proxy.Handler.CallsTo("dw-3:7001"));
        }

        [Fact]
        public async Task ABrokenNodeIsFailedOverToTheNextOneInTheRotation()
        {
            using ProxyHarness proxy = new ProxyPipelineBuilder().Build();
            proxy.Handler.Respond("dw-1:7001", UpstreamBehavior.ServerError());
            proxy.Handler.Respond("dw-2:7001", UpstreamBehavior.Ok("""{"ok":true}"""));

            ProxyResponse response = await proxy.GetAsync(UncachedPath);

            Assert.Equal(200, response.StatusCode);
            Assert.Equal("dw-2", response.UpstreamName);
            Assert.Equal(1, proxy.Metrics.Read(ProxyEvent.Retry));
        }

        [Fact]
        public async Task ANodeThatNeverAnswersIsAbandonedOnItsTimeout()
        {
            using ProxyHarness proxy = new ProxyPipelineBuilder().With("PROXY_UPSTREAM_TIMEOUT_MS", "100").Build();
            proxy.Handler.Respond("dw-1:7001", UpstreamBehavior.Hang());
            proxy.Handler.Respond("dw-2:7001", UpstreamBehavior.Ok("""{"ok":true}"""));

            ProxyResponse response = await proxy.GetAsync(UncachedPath);

            Assert.Equal(200, response.StatusCode);
            Assert.Equal("dw-2", response.UpstreamName);
        }

        // The timeout must not be trigger happy: a node that is merely slow still
        // answers, and the request is not sent twice.
        [Fact]
        public async Task ANodeThatIsSlowButInsideTheTimeoutStillAnswers()
        {
            using ProxyHarness proxy = new ProxyPipelineBuilder()
                .WithUpstreams("dw-1")
                .With("PROXY_UPSTREAM_TIMEOUT_MS", "1000")
                .Build();
            proxy.Handler.Respond(
                "dw-1:7001", UpstreamBehavior.Slow(TimeSpan.FromMilliseconds(100), """{"ok":true}"""));

            ProxyResponse response = await proxy.GetAsync(UncachedPath);

            Assert.Equal(200, response.StatusCode);
            Assert.Equal(1, proxy.Handler.CallsTo("dw-1:7001"));
            Assert.Equal(0, proxy.Metrics.Read(ProxyEvent.Retry));
        }

        [Fact]
        public async Task AnUnreachableNodeIsFailedOverToo()
        {
            using ProxyHarness proxy = new ProxyPipelineBuilder().Build();
            proxy.Handler.Respond("dw-1:7001", UpstreamBehavior.Unreachable());
            proxy.Handler.Respond("dw-2:7001", UpstreamBehavior.Ok("""{"ok":true}"""));

            Assert.Equal("dw-2", (await proxy.GetAsync(UncachedPath)).UpstreamName);
        }

        // Controlled degradation: the client gets a quick refusal instead of hanging.
        [Fact]
        public async Task WhenEveryNodeIsDownTheProxyRefusesOnTheirBehalf()
        {
            using ProxyHarness proxy = new ProxyPipelineBuilder().Build();
            proxy.Handler.Respond("dw-1:7001", UpstreamBehavior.Unreachable());
            proxy.Handler.Respond("dw-2:7001", UpstreamBehavior.Unreachable());

            ProxyResponse response = await proxy.GetAsync(UncachedPath);

            Assert.Equal(503, response.StatusCode);
            Assert.Contains("UpstreamUnavailable", Body(response));
            Assert.Equal(string.Empty, response.UpstreamName);
        }

        // A 5xx that every attempt returned is still the warehouse's answer and is
        // passed on rather than replaced.
        [Fact]
        public async Task AnUpstreamErrorIsReturnedWhenNoAttemptSucceeds()
        {
            using ProxyHarness proxy = new ProxyPipelineBuilder().Build();
            proxy.Handler.Respond("dw-1:7001", UpstreamBehavior.ServerError());
            proxy.Handler.Respond("dw-2:7001", UpstreamBehavior.ServerError());

            ProxyResponse response = await proxy.GetAsync(UncachedPath);

            Assert.Equal(500, response.StatusCode);
            Assert.Contains("boom", Body(response));
        }

        // A rejection is the node working correctly: it must not be retried elsewhere.
        [Fact]
        public async Task AClientErrorIsReturnedImmediatelyWithoutRetrying()
        {
            using ProxyHarness proxy = new ProxyPipelineBuilder().Build();
            proxy.Handler.Respond("dw-1:7001", UpstreamBehavior.BadRequest());

            ProxyResponse response = await proxy.GetAsync(UncachedPath);

            Assert.Equal(400, response.StatusCode);
            Assert.Equal(0, proxy.Metrics.Read(ProxyEvent.Retry));
            Assert.Equal(0, proxy.Metrics.Read(ProxyEvent.UpstreamFailure));
        }

        [Fact]
        public async Task AClientErrorDoesNotCountAgainstTheNodeBreaker()
        {
            using ProxyHarness proxy = new ProxyPipelineBuilder()
                .WithUpstreams("dw-1")
                .With("PROXY_BREAKER_FAILURES", "2")
                .Build();
            proxy.Handler.Respond("dw-1:7001", UpstreamBehavior.BadRequest());

            await proxy.GetAsync(UncachedPath);
            await proxy.GetAsync(UncachedPath);
            await proxy.GetAsync(UncachedPath);

            Assert.Equal(CircuitState.Closed, proxy.Upstream("dw-1").Breaker.State);
        }

        [Fact]
        public async Task ANodeThatKeepsFailingHasItsBreakerOpened()
        {
            using ProxyHarness proxy = new ProxyPipelineBuilder()
                .With("PROXY_BREAKER_FAILURES", "2")
                .Build();
            proxy.Handler.Respond("dw-1:7001", UpstreamBehavior.ServerError());

            // Round robin means only every other request starts at the broken node.
            for (int request = 0; request < 4; request++)
            {
                await proxy.GetAsync(UncachedPath);
            }

            Assert.Equal(CircuitState.Open, proxy.Upstream("dw-1").Breaker.State);
        }

        // Once the breaker is open the dead node costs a refusal, not a timeout, and
        // the healthy node serves the traffic.
        [Fact]
        public async Task AnOpenBreakerStopsSendingToTheDeadNode()
        {
            using ProxyHarness proxy = new ProxyPipelineBuilder()
                .With("PROXY_BREAKER_FAILURES", "1")
                .Build();
            proxy.Handler.Respond("dw-1:7001", UpstreamBehavior.ServerError());
            proxy.Handler.Respond("dw-2:7001", UpstreamBehavior.Ok("""{"ok":true}"""));
            await proxy.GetAsync(UncachedPath);
            int callsBefore = proxy.Handler.CallsTo("dw-1:7001");

            for (int request = 0; request < 4; request++)
            {
                Assert.Equal(200, (await proxy.GetAsync(UncachedPath)).StatusCode);
            }

            Assert.Equal(callsBefore, proxy.Handler.CallsTo("dw-1:7001"));
            Assert.True(proxy.Metrics.Read(ProxyEvent.BreakerShortCircuit) > 0);
        }

        [Fact]
        public async Task ARecoveredNodeIsTakenBackIntoTheRotation()
        {
            using ProxyHarness proxy = new ProxyPipelineBuilder()
                .WithUpstreams("dw-1")
                .With("PROXY_BREAKER_FAILURES", "1")
                .With("PROXY_BREAKER_OPEN_MS", "1000")
                .Build();
            proxy.Handler.Respond("dw-1:7001", UpstreamBehavior.ServerError());
            await proxy.GetAsync(UncachedPath);

            proxy.Handler.Respond("dw-1:7001", UpstreamBehavior.Ok("""{"ok":true}"""));
            proxy.Clock.Advance(TimeSpan.FromSeconds(1));

            Assert.Equal(200, (await proxy.GetAsync(UncachedPath)).StatusCode);
            Assert.Equal(CircuitState.Closed, proxy.Upstream("dw-1").Breaker.State);
        }

        // Bulkhead: a slow node may only hold its own slots, and the request that does
        // not fit is sent to another node instead of queueing behind it.
        [Fact]
        public async Task ASaturatedNodeRejectsFurtherRequestsInsteadOfQueueing()
        {
            using ProxyHarness proxy = new ProxyPipelineBuilder()
                .With("PROXY_BULKHEAD_CAPACITY", "1")
                .With("PROXY_UPSTREAM_TIMEOUT_MS", "400")
                .Build();
            proxy.Handler.Respond("dw-1:7001", UpstreamBehavior.Hang());
            proxy.Handler.Respond("dw-2:7001", UpstreamBehavior.Ok("""{"ok":true}"""));

            Task<ProxyResponse>[] inFlight =
            [
                proxy.GetAsync(UncachedPath),
                proxy.GetAsync(UncachedPath),
                proxy.GetAsync(UncachedPath),
            ];
            ProxyResponse[] responses = await Task.WhenAll(inFlight);

            Assert.All(responses, response => Assert.Equal(200, response.StatusCode));
            Assert.True(proxy.Metrics.Read(ProxyEvent.BulkheadRejection) > 0);
        }

        [Fact]
        public async Task ASafeReadIsAnsweredFromTheCacheTheSecondTime()
        {
            using ProxyHarness proxy = new ProxyPipelineBuilder().WithUpstreams("dw-1").Build();
            proxy.Handler.Respond("dw-1:7001", UpstreamBehavior.Ok("""{"total":1}"""));

            ProxyResponse first = await proxy.GetAsync(CachedPath, "limit=5");
            ProxyResponse second = await proxy.GetAsync(CachedPath, "limit=5");

            Assert.False(first.FromCache);
            Assert.True(second.FromCache);
            Assert.Equal(Body(first), Body(second));
            Assert.Equal(1, proxy.Handler.CallsTo("dw-1:7001"));
        }

        [Fact]
        public async Task TheCacheIgnoresTheOrderOfTheQueryParameters()
        {
            using ProxyHarness proxy = new ProxyPipelineBuilder().WithUpstreams("dw-1").Build();

            await proxy.GetAsync(CachedPath, "offset=0&limit=5");
            ProxyResponse second = await proxy.GetAsync(CachedPath, "limit=5&offset=0");

            Assert.True(second.FromCache);
        }

        [Fact]
        public async Task TheCacheKeepsTheRepresentationsApart()
        {
            using ProxyHarness proxy = new ProxyPipelineBuilder().WithUpstreams("dw-1").Build();

            await proxy.GetAsync(CachedPath, accept: "application/json");
            ProxyResponse asXml = await proxy.GetAsync(CachedPath, accept: "application/xml");

            Assert.False(asXml.FromCache);
            Assert.Equal(2, proxy.Handler.CallsTo("dw-1:7001"));
        }

        [Fact]
        public async Task AnEntryIsRefetchedOnceItsTtlHasPassed()
        {
            using ProxyHarness proxy = new ProxyPipelineBuilder()
                .WithUpstreams("dw-1")
                .With("PROXY_CACHE_TTL_MS", "1000")
                .Build();

            await proxy.GetAsync(CachedPath);
            proxy.Clock.Advance(TimeSpan.FromSeconds(1));
            ProxyResponse afterExpiry = await proxy.GetAsync(CachedPath);

            Assert.False(afterExpiry.FromCache);
            Assert.Equal(2, proxy.Handler.CallsTo("dw-1:7001"));
        }

        // A write makes the cached reads stale, so they are dropped at once rather
        // than waiting for the TTL to run out.
        [Fact]
        public async Task AWriteInvalidatesTheCachedReadsOfTheSameFamily()
        {
            using ProxyHarness proxy = new ProxyPipelineBuilder().WithUpstreams("dw-1").Build();
            await proxy.GetAsync(CachedPath);

            await proxy.PutAsync("/messages/0194f0c0-0000-7000-8000-000000000001");
            ProxyResponse afterWrite = await proxy.GetAsync(CachedPath);

            Assert.False(afterWrite.FromCache);
            Assert.Equal(1, proxy.Metrics.Read(ProxyEvent.CacheInvalidation));
        }

        // A 5xx does not prove the write was not applied (the node may have stored it
        // and failed afterwards), so it invalidates too.
        [Fact]
        public async Task AWriteThatFailsWithAServerErrorStillInvalidates()
        {
            using ProxyHarness proxy = new ProxyPipelineBuilder().WithUpstreams("dw-1").Build();
            await proxy.GetAsync(CachedPath);
            proxy.Handler.Respond("dw-1:7001",
                UpstreamBehavior.ForMethod("PUT", UpstreamBehavior.ServerError(), UpstreamBehavior.Ok("{}")));

            await proxy.PutAsync("/messages/0194f0c0-0000-7000-8000-000000000001");

            Assert.Equal(1, proxy.Metrics.Read(ProxyEvent.CacheInvalidation));
            Assert.False((await proxy.GetAsync(CachedPath)).FromCache);
        }

        // The write timed out at the proxy, but the node may still apply it. The cache is
        // invalidated and nothing is stored for one TTL, after which caching resumes.
        [Fact]
        public async Task AWriteThatTimesOutStillInvalidatesAndHoldsTheCacheOffForOneTtl()
        {
            using ProxyHarness proxy = new ProxyPipelineBuilder()
                .WithUpstreams("dw-1")
                .With("PROXY_UPSTREAM_TIMEOUT_MS", "100")
                .With("PROXY_MAX_ATTEMPTS", "1")
                .Build();
            proxy.Handler.Respond("dw-1:7001",
                UpstreamBehavior.ForMethod("PUT", UpstreamBehavior.Hang(), UpstreamBehavior.Ok("""{"total":1}""")));
            await proxy.GetAsync(CachedPath);

            ProxyResponse write = await proxy.PutAsync("/messages/0194f0c0-0000-7000-8000-000000000001");
            ProxyResponse firstRead = await proxy.GetAsync(CachedPath);
            ProxyResponse secondRead = await proxy.GetAsync(CachedPath);

            Assert.Equal(503, write.StatusCode);
            Assert.False(firstRead.FromCache);
            Assert.False(secondRead.FromCache);
            Assert.True(proxy.Metrics.Read(ProxyEvent.CacheStoreSkipped) >= 2);

            proxy.Clock.Advance(TimeSpan.FromSeconds(5));
            await proxy.GetAsync(CachedPath);
            Assert.True((await proxy.GetAsync(CachedPath)).FromCache);
        }

        // The race the generation counter closes: a GET reaches the node before a PUT,
        // its reply (the old value) comes back after the PUT invalidated, and it must
        // not be stored, or the old value would be served until the TTL ran out.
        [Fact]
        public async Task AReadThatStartedBeforeAWriteDoesNotPutTheOldReplyBackInTheCache()
        {
            using ProxyHarness proxy = new ProxyPipelineBuilder()
                .With("PROXY_UPSTREAM_TIMEOUT_MS", "5000")
                .Build();
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            proxy.Handler.Respond("dw-1:7001", UpstreamBehavior.Gated(gate.Task, """{"total":0}"""));
            proxy.Handler.Respond("dw-2:7001", UpstreamBehavior.Ok("""{"total":1}"""));

            // Round robin: the read starts at dw-1, where it is held, the write at dw-2.
            Task<ProxyResponse> readBeforeWrite = proxy.GetAsync(CachedPath);
            await WaitUntilAsync(() => proxy.Handler.CallsTo("dw-1:7001") == 1);
            await proxy.PutAsync("/messages/0194f0c0-0000-7000-8000-000000000001");
            gate.SetResult();
            ProxyResponse stale = await readBeforeWrite;

            ProxyResponse next = await proxy.GetAsync(CachedPath);

            Assert.Equal("""{"total":0}""", Body(stale));
            Assert.False(next.FromCache);
            Assert.Equal(1, proxy.Metrics.Read(ProxyEvent.CacheStoreSkipped));
        }

        // The attempt timed out, but the node may have leased the deliveries before the
        // proxy gave up. A blind retry would lease other ones on the next node and leave
        // these leased to nobody, so the pull is answered with a refusal instead and the
        // receiver repeats it itself.
        [Fact]
        public async Task ADeliveryPullWithoutAPullIdIsNotRetriedAfterATimeout()
        {
            using ProxyHarness proxy = new ProxyPipelineBuilder().With("PROXY_UPSTREAM_TIMEOUT_MS", "100").Build();
            proxy.Handler.Respond("dw-1:7001", UpstreamBehavior.Hang());
            proxy.Handler.Respond("dw-2:7001", UpstreamBehavior.Ok("""{"items":[]}"""));

            ProxyResponse response = await proxy.GetAsync(DeliveryPullPath, "limit=5");

            Assert.Equal(503, response.StatusCode);
            Assert.Equal(0, proxy.Handler.CallsTo("dw-2:7001"));
            Assert.Equal(1, proxy.Metrics.Read(ProxyEvent.RetrySuppressed));
        }

        [Fact]
        public async Task ADeliveryPullWithoutAPullIdIsNotRetriedAfterAServerError()
        {
            using ProxyHarness proxy = new ProxyPipelineBuilder().Build();
            proxy.Handler.Respond("dw-1:7001", UpstreamBehavior.ServerError());

            ProxyResponse response = await proxy.GetAsync(DeliveryPullPath);

            Assert.Equal(500, response.StatusCode);
            Assert.Equal(0, proxy.Handler.CallsTo("dw-2:7001"));
        }

        // With a pullId the warehouse recognises the repeat and hands back the same
        // deliveries, so the pull fails over like any other read.
        [Fact]
        public async Task ADeliveryPullWithAPullIdFailsOverLikeAnyOtherRead()
        {
            using ProxyHarness proxy = new ProxyPipelineBuilder().With("PROXY_UPSTREAM_TIMEOUT_MS", "100").Build();
            proxy.Handler.Respond("dw-1:7001", UpstreamBehavior.Hang());
            proxy.Handler.Respond("dw-2:7001", UpstreamBehavior.Ok("""{"items":[]}"""));

            ProxyResponse response = await proxy.GetAsync(
                DeliveryPullPath, "limit=5&pullId=0194f0c0-0000-7000-8000-0000000000aa");

            Assert.Equal(200, response.StatusCode);
            Assert.Equal("dw-2", response.UpstreamName);
            Assert.Equal(0, proxy.Metrics.Read(ProxyEvent.RetrySuppressed));
        }

        // An open breaker refuses inside the proxy: the request never reached the node,
        // so even a pull without a pullId moves on to the next one.
        [Fact]
        public async Task ADeliveryPullStillMovesOnWhenTheBreakerRefused()
        {
            using ProxyHarness proxy = new ProxyPipelineBuilder().With("PROXY_BREAKER_FAILURES", "1").Build();
            proxy.Handler.Respond("dw-1:7001", UpstreamBehavior.ServerError());
            proxy.Handler.Respond("dw-2:7001", UpstreamBehavior.Ok("""{"items":[]}"""));
            await proxy.GetAsync(UncachedPath);       // starts at dw-1 and opens its breaker
            await proxy.GetAsync(DeliveryPullPath);   // starts at dw-2

            ProxyResponse response = await proxy.GetAsync(DeliveryPullPath); // starts at dw-1 again

            Assert.Equal(200, response.StatusCode);
            Assert.Equal("dw-2", response.UpstreamName);
            Assert.Equal(0, proxy.Metrics.Read(ProxyEvent.RetrySuppressed));
        }

        // The evidence runs compare the same stack with and without the cache, switched
        // through PUT /proxy/admin/cache.
        [Fact]
        public async Task WithTheCacheSwitchedOffEveryReadReachesANode()
        {
            using ProxyHarness proxy = new ProxyPipelineBuilder().WithUpstreams("dw-1").Build();
            await proxy.GetAsync(CachedPath);
            await proxy.Cache.SetEnabledAsync(false);

            ProxyResponse first = await proxy.GetAsync(CachedPath);
            ProxyResponse second = await proxy.GetAsync(CachedPath);

            Assert.False(first.FromCache);
            Assert.False(second.FromCache);
            Assert.Equal(3, proxy.Handler.CallsTo("dw-1:7001"));
            Assert.Equal(0, await proxy.Cache.CountAsync());
        }

        [Fact]
        public async Task SwitchingTheCacheBackOnCachesAgain()
        {
            using ProxyHarness proxy = new ProxyPipelineBuilder().WithUpstreams("dw-1").Build();
            await proxy.Cache.SetEnabledAsync(false);
            await proxy.GetAsync(CachedPath);
            await proxy.Cache.SetEnabledAsync(true);

            await proxy.GetAsync(CachedPath);

            Assert.True((await proxy.GetAsync(CachedPath)).FromCache);
        }

        // The cache is an optimization: when its backend is unreachable the reads are
        // answered by the nodes and the proxy keeps serving, with the failures counted
        // so an evidence run shows what the lost hit ratio cost.
        [Fact]
        public async Task WithTheCacheBackendDownEveryReadStillReachesANode()
        {
            using ProxyHarness proxy = new ProxyPipelineBuilder().WithUpstreams("dw-1").Build();
            await proxy.GetAsync(CachedPath);
            proxy.Store.IsFailing = true;

            ProxyResponse first = await proxy.GetAsync(CachedPath);
            ProxyResponse second = await proxy.GetAsync(CachedPath);

            Assert.Equal(200, first.StatusCode);
            Assert.False(first.FromCache);
            Assert.False(second.FromCache);
            Assert.Equal(3, proxy.Handler.CallsTo("dw-1:7001"));
            Assert.Equal(2, proxy.Metrics.Read(ProxyEvent.CacheBackendError));
            Assert.Equal(2, proxy.Metrics.Read(ProxyEvent.CacheStoreSkipped));
        }

        // The write itself must not fail because the cache could not be told about it.
        // Nothing was invalidated, which is why that is reported rather than counted as
        // an invalidation.
        [Fact]
        public async Task AWriteStillSucceedsWhenTheCacheBackendCannotBeInvalidated()
        {
            using ProxyHarness proxy = new ProxyPipelineBuilder().WithUpstreams("dw-1").Build();
            proxy.Store.IsFailing = true;

            ProxyResponse write = await proxy.PutAsync("/messages/0194f0c0-0000-7000-8000-000000000001");

            Assert.Equal(200, write.StatusCode);
            Assert.Equal(0, proxy.Metrics.Read(ProxyEvent.CacheInvalidation));
            Assert.Equal(1, proxy.Metrics.Read(ProxyEvent.CacheBackendError));
        }

        [Fact]
        public async Task OnceTheBackendAnswersAgainTheCacheServesAgain()
        {
            using ProxyHarness proxy = new ProxyPipelineBuilder().WithUpstreams("dw-1").Build();
            proxy.Store.IsFailing = true;
            await proxy.GetAsync(CachedPath);

            proxy.Store.IsFailing = false;
            await proxy.GetAsync(CachedPath);

            Assert.True((await proxy.GetAsync(CachedPath)).FromCache);
        }

        private static async Task WaitUntilAsync(Func<bool> condition)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while (!condition())
            {
                await Task.Delay(5, timeout.Token);
            }
        }

        [Fact]
        public async Task TheDeliveryPullIsNeverServedFromTheCache()
        {
            using ProxyHarness proxy = new ProxyPipelineBuilder().WithUpstreams("dw-1").Build();

            await proxy.GetAsync(DeliveryPullPath);
            ProxyResponse second = await proxy.GetAsync(DeliveryPullPath);

            Assert.False(second.FromCache);
            Assert.Equal(2, proxy.Handler.CallsTo("dw-1:7001"));
        }

        [Fact]
        public async Task AnUnsuccessfulReadIsNotCached()
        {
            using ProxyHarness proxy = new ProxyPipelineBuilder().WithUpstreams("dw-1").Build();
            proxy.Handler.Respond("dw-1:7001", UpstreamBehavior.Status(System.Net.HttpStatusCode.NotFound, "{}"));

            await proxy.GetAsync(CachedPath);
            ProxyResponse second = await proxy.GetAsync(CachedPath);

            Assert.False(second.FromCache);
        }

        [Fact]
        public async Task TheMetricsReportWhatThePipelineDid()
        {
            using ProxyHarness proxy = new ProxyPipelineBuilder().WithUpstreams("dw-1").Build();

            await proxy.GetAsync(CachedPath);
            await proxy.GetAsync(CachedPath);

            ProxyMetricsResource report = await proxy.Reporter.ReportAsync();
            Assert.Equal(1, report.CacheHits);
            Assert.Equal(1, report.CacheMisses);
            Assert.Equal(0.5, report.CacheHitRatio);
            Assert.Equal(1, report.UpstreamAttempts);
            Assert.Equal(1, report.CachedEntries);
            Assert.Single(report.Upstreams);
            Assert.Equal("Closed", report.Upstreams[0].BreakerState);
        }

        [Fact]
        public async Task AnIdleProxyReportsAnEmptyDistribution()
        {
            using ProxyHarness proxy = new ProxyPipelineBuilder().Build();

            ProxyMetricsResource report = await proxy.Reporter.ReportAsync();

            Assert.Equal(0, report.TotalRequests);
            Assert.Equal(0, report.CacheHitRatio);
            Assert.Equal(0, report.EndToEnd.Count);
        }
    }
}
