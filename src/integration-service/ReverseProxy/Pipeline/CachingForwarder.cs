using ReverseProxy.Caching;
using ReverseProxy.Metrics;
using shared.Logging;

namespace ReverseProxy.Pipeline
{
    // Outermost stage: answers safe reads from the cache and keeps the cache honest.
    // A reply is only reused while it is younger than the TTL, and a successful write
    // drops the entries it could have made stale.
    public sealed class CachingForwarder : IRequestForwarder
    {
        private readonly IRequestForwarder _inner;
        private readonly ResponseCache _cache;
        private readonly ProxyMetrics _metrics;
        private readonly FileLogger _logger;

        public CachingForwarder(
            IRequestForwarder inner, ResponseCache cache, ProxyMetrics metrics, FileLogger logger)
        {
            _inner = inner;
            _cache = cache;
            _metrics = metrics;
            _logger = logger;
        }

        public async Task<ProxyResponse> ForwardAsync(ProxyRequest request, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(request);
            if (!CachePolicy.IsCacheable(request))
            {
                return await ForwardAndInvalidateAsync(request, ct);
            }
            return await ServeFromCacheAsync(request, ct);
        }

        private async Task<ProxyResponse> ServeFromCacheAsync(ProxyRequest request, CancellationToken ct)
        {
            CacheKey key = CacheKey.Create(request.Path, request.Query, request.Accept);
            if (_cache.TryGet(key, out ProxyResponse? cached))
            {
                _metrics.Count(ProxyEvent.CacheHit);
                return cached!;
            }
            _metrics.Count(ProxyEvent.CacheMiss);

            ProxyResponse response = await _inner.ForwardAsync(request, ct);
            if (response.IsCacheable)
            {
                _cache.Store(key, response);
            }
            return response;
        }

        private async Task<ProxyResponse> ForwardAndInvalidateAsync(ProxyRequest request, CancellationToken ct)
        {
            ProxyResponse response = await _inner.ForwardAsync(request, ct);
            if (request.IsWrite && !response.IsUpstreamFailure)
            {
                InvalidateFor(request);
            }
            return response;
        }

        private void InvalidateFor(ProxyRequest request)
        {
            int dropped = _cache.Invalidate(CachePolicy.InvalidationPrefix);
            if (dropped == 0)
            {
                return;
            }
            _metrics.Count(ProxyEvent.CacheInvalidation);
            _logger.Log("Proxy", "Info", $"{request.Method} {request.Path} invalidated {dropped} cached reply(ies)");
        }
    }
}
