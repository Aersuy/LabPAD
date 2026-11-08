using Microsoft.AspNetCore.Http;
using ReverseProxy.Metrics;
using ReverseProxy.Pipeline;
using System.Text;

namespace UnitTests.Http
{
    // The ASP.NET edge of the proxy: how a request is turned into a ProxyRequest and
    // how the reply is written back.
    public class ProxyEndpointTests
    {
        private sealed class CapturingForwarder : IRequestForwarder
        {
            private readonly ProxyResponse _reply;

            public CapturingForwarder(ProxyResponse reply)
            {
                _reply = reply;
            }

            public ProxyRequest? Received { get; private set; }

            public Task<ProxyResponse> ForwardAsync(ProxyRequest request, CancellationToken ct)
            {
                Received = request;
                return Task.FromResult(_reply);
            }
        }

        private static ProxyResponse Reply(int statusCode = 200, bool fromCache = false) => new()
        {
            StatusCode = statusCode,
            ContentType = "application/json",
            Body = Encoding.UTF8.GetBytes("""{"ok":true}"""),
            UpstreamName = "dw-1",
            FromCache = fromCache,
        };

        private static DefaultHttpContext Context(string method, string path, string query, byte[]? body = null)
        {
            var context = new DefaultHttpContext();
            context.Request.Method = method;
            context.Request.Path = path;
            context.Request.QueryString = new QueryString(query);
            context.Request.Headers.Accept = "application/xml";
            context.Response.Body = new MemoryStream();
            if (body is not null)
            {
                context.Request.Body = new MemoryStream(body);
                context.Request.ContentType = "application/json";
            }
            return context;
        }

        private static (ProxyEndpoint Endpoint, CapturingForwarder Forwarder) Build(ProxyResponse reply)
        {
            var forwarder = new CapturingForwarder(reply);
            var endpoint = new ProxyEndpoint(forwarder, new ProxyMetrics(64), TimeProvider.System);
            return (endpoint, forwarder);
        }

        [Fact]
        public async Task TheMethodPathQueryAndAcceptAreCarriedOver()
        {
            (ProxyEndpoint endpoint, CapturingForwarder forwarder) = Build(Reply());

            await endpoint.HandleAsync(Context("GET", "/messages", "?limit=5"));

            Assert.Equal("GET", forwarder.Received!.Method);
            Assert.Equal("/messages", forwarder.Received.Path);
            Assert.Equal("limit=5", forwarder.Received.Query);
            Assert.Equal("application/xml", forwarder.Received.Accept);
        }

        [Fact]
        public async Task TheStatusContentTypeAndBodyAreWrittenBack()
        {
            (ProxyEndpoint endpoint, _) = Build(Reply(statusCode: 201));
            DefaultHttpContext context = Context("GET", "/messages", string.Empty);

            await endpoint.HandleAsync(context);

            Assert.Equal(201, context.Response.StatusCode);
            Assert.Equal("application/json", context.Response.ContentType);
            Assert.Equal("""{"ok":true}""", ReadResponse(context));
        }

        [Fact]
        public async Task TheCacheAndUpstreamHeadersDescribeHowTheReplyWasProduced()
        {
            (ProxyEndpoint endpoint, _) = Build(Reply(fromCache: true));
            DefaultHttpContext context = Context("GET", "/messages", string.Empty);

            await endpoint.HandleAsync(context);

            Assert.Equal("HIT", context.Response.Headers["X-Proxy-Cache"]);
            Assert.Equal("dw-1", context.Response.Headers["X-Proxy-Upstream"]);
        }

        [Fact]
        public async Task AReplyTheProxyProducedItselfReportsNoUpstream()
        {
            var reply = new ProxyResponse
            {
                StatusCode = 503,
                ContentType = "application/json",
                Body = [],
                UpstreamName = string.Empty,
            };
            (ProxyEndpoint endpoint, _) = Build(reply);
            DefaultHttpContext context = Context("GET", "/messages", string.Empty);

            await endpoint.HandleAsync(context);

            Assert.Equal("none", context.Response.Headers["X-Proxy-Upstream"]);
        }

        [Fact]
        public async Task ARequestBodyIsBufferedSoARetryCanReplayIt()
        {
            byte[] body = Encoding.UTF8.GetBytes("""{"content":"hello"}""");
            (ProxyEndpoint endpoint, CapturingForwarder forwarder) = Build(Reply());
            DefaultHttpContext context = Context("PUT", "/messages/1", string.Empty, body);
            context.Request.ContentLength = body.Length;

            await endpoint.HandleAsync(context);

            Assert.Equal(body, forwarder.Received!.Body);
            Assert.Equal("application/json", forwarder.Received.ContentType);
        }

        // A chunked request carries no Content-Length; the body must still be read.
        [Fact]
        public async Task ARequestBodyWithoutAContentLengthIsStillRead()
        {
            byte[] body = Encoding.UTF8.GetBytes("""{"content":"chunked"}""");
            (ProxyEndpoint endpoint, CapturingForwarder forwarder) = Build(Reply());
            DefaultHttpContext context = Context("PUT", "/messages/1", string.Empty, body);
            context.Request.ContentLength = null;

            await endpoint.HandleAsync(context);

            Assert.Equal(body, forwarder.Received!.Body);
        }

        [Fact]
        public async Task ARequestWithoutABodyForwardsAnEmptyOne()
        {
            (ProxyEndpoint endpoint, CapturingForwarder forwarder) = Build(Reply());

            await endpoint.HandleAsync(Context("GET", "/messages", string.Empty));

            Assert.Empty(forwarder.Received!.Body);
        }

        [Fact]
        public async Task EveryRequestIsCountedAndTimed()
        {
            var metrics = new ProxyMetrics(64);
            var endpoint = new ProxyEndpoint(new CapturingForwarder(Reply()), metrics, TimeProvider.System);

            await endpoint.HandleAsync(Context("GET", "/messages", string.Empty));

            Assert.Equal(1, metrics.Read(ProxyEvent.Request));
            Assert.Equal(1, metrics.SummarizeEndToEnd().Count);
        }

        [Fact]
        public async Task ACacheHitIsTimedSeparatelyFromTheRest()
        {
            var metrics = new ProxyMetrics(64);
            var endpoint = new ProxyEndpoint(new CapturingForwarder(Reply(fromCache: true)), metrics, TimeProvider.System);

            await endpoint.HandleAsync(Context("GET", "/messages", string.Empty));

            Assert.Equal(1, metrics.SummarizeCacheHits().Count);
        }

        [Fact]
        public async Task AServerErrorIsCountedAsAFailedRequest()
        {
            var metrics = new ProxyMetrics(64);
            var endpoint = new ProxyEndpoint(new CapturingForwarder(Reply(statusCode: 503)), metrics, TimeProvider.System);

            await endpoint.HandleAsync(Context("GET", "/messages", string.Empty));

            Assert.Equal(1, metrics.Read(ProxyEvent.FailedRequest));
        }

        private static string ReadResponse(HttpContext context)
        {
            context.Response.Body.Position = 0;
            return new StreamReader(context.Response.Body).ReadToEnd();
        }
    }
}
