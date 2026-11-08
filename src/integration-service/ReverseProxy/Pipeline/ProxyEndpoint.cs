using ReverseProxy.Metrics;

namespace ReverseProxy.Pipeline
{
    // The only impure edge of the proxy: turns an ASP.NET request into a ProxyRequest,
    // runs the pipeline and writes the reply back. Kestrel serves the requests
    // concurrently, one thread pool thread per request.
    public sealed class ProxyEndpoint
    {
        private const string CacheHeader = "X-Proxy-Cache";
        private const string UpstreamHeader = "X-Proxy-Upstream";

        private readonly IRequestForwarder _pipeline;
        private readonly ProxyMetrics _metrics;
        private readonly TimeProvider _clock;

        public ProxyEndpoint(IRequestForwarder pipeline, ProxyMetrics metrics, TimeProvider clock)
        {
            _pipeline = pipeline;
            _metrics = metrics;
            _clock = clock;
        }

        public async Task HandleAsync(HttpContext context)
        {
            ArgumentNullException.ThrowIfNull(context);
            _metrics.Count(ProxyEvent.Request);
            long startedAt = _clock.GetTimestamp();

            ProxyRequest request = await ReadRequestAsync(context);
            ProxyResponse response = await _pipeline.ForwardAsync(request, context.RequestAborted);

            RecordLatency(response, startedAt);
            await WriteResponseAsync(context, response);
        }

        private static async Task<ProxyRequest> ReadRequestAsync(HttpContext context)
        {
            HttpRequest request = context.Request;
            return new ProxyRequest
            {
                Method = request.Method,
                Path = request.Path.HasValue ? request.Path.Value! : "/",
                Query = request.QueryString.HasValue ? request.QueryString.Value!.TrimStart('?') : string.Empty,
                Accept = request.Headers.Accept.ToString(),
                ContentType = request.ContentType,
                Body = await ReadBodyAsync(request, context.RequestAborted),
            };
        }

        // The body is buffered because a retry has to replay it. Kestrel already
        // rejects anything above MaxRequestBodySize with a 413. The stream is always
        // drained rather than trusting Content-Length: a chunked request has none,
        // and skipping it would forward the request without its body.
        private static async Task<byte[]> ReadBodyAsync(HttpRequest request, CancellationToken ct)
        {
            if (request.ContentLength is 0)
            {
                return [];
            }
            using var buffer = new MemoryStream();
            await request.Body.CopyToAsync(buffer, ct);
            return buffer.ToArray();
        }

        private static async Task WriteResponseAsync(HttpContext context, ProxyResponse response)
        {
            context.Response.StatusCode = response.StatusCode;
            if (response.ContentType is not null)
            {
                context.Response.ContentType = response.ContentType;
            }
            context.Response.Headers[CacheHeader] = response.FromCache ? "HIT" : "MISS";
            context.Response.Headers[UpstreamHeader] =
                response.UpstreamName.Length == 0 ? "none" : response.UpstreamName;
            await context.Response.Body.WriteAsync(response.Body, context.RequestAborted);
        }

        private void RecordLatency(ProxyResponse response, long startedAt)
        {
            double elapsed = _clock.GetElapsedTime(startedAt).TotalMilliseconds;
            _metrics.EndToEnd.Add(elapsed);
            if (response.FromCache)
            {
                _metrics.CacheHitLatency.Add(elapsed);
            }
            if (response.IsUpstreamFailure)
            {
                _metrics.Count(ProxyEvent.FailedRequest);
            }
        }
    }
}
