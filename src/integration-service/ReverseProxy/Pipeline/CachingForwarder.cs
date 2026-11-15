using ReverseProxy.Caching;
using ReverseProxy.Metrics;
using shared.Logging;

namespace ReverseProxy.Pipeline
{
    // Outermost stage: answers safe reads from the cache and keeps the cache honest.
    // A reply is only reused while it is younger than the TTL, and every write drops
    // the entries it could have made stale.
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
            if (request.IsWrite)
            {
                return await ForwardAndInvalidateAsync(request, ct);
            }
            if (!_cache.Enabled || !CachePolicy.IsCacheable(request))
            {
                return await _inner.ForwardAsync(request, ct);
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

            // Read before forwarding: if a write invalidates while this read is in
            // flight, the reply may be the old value and must not be stored.
            long generation = _cache.Generation;
            ProxyResponse response = await _inner.ForwardAsync(request, ct);
            if (response.IsCacheable && !_cache.Store(key, response, generation))
            {
                _metrics.Count(ProxyEvent.CacheStoreSkipped);
            }
            return response;
        }

        // Every write invalidates, whatever its outcome. A 5xx, a timeout or a client
        // that went away does not mean the write was not applied: the warehouse may have
        // stored it and only the reply was lost, or may still be storing it. Such an
        // uncertain write also holds the cache off for one TTL, so a read that lands
        // before the late write is applied cannot store the old value.
        private async Task<ProxyResponse> ForwardAndInvalidateAsync(ProxyRequest request, CancellationToken ct)
        {
            ProxyResponse? response = null;
            try
            {
                response = await _inner.ForwardAsync(request, ct);
                return response;
            }
            finally
            {
                bool outcomeKnown = response is not null && !response.IsUpstreamFailure;
                InvalidateFor(request, outcomeKnown);
            }
        }

        private void InvalidateFor(ProxyRequest request, bool outcomeKnown)
        {
            TimeSpan holdOff = outcomeKnown ? TimeSpan.Zero : _cache.TimeToLive;
            int dropped = _cache.Invalidate(CachePolicy.InvalidationPrefix, holdOff);
            _metrics.Count(ProxyEvent.CacheInvalidation);
            if (!outcomeKnown)
            {
                _logger.Log("Proxy", "Warning",
                    $"{request.Method} {request.PathAndQuery} ended without a known outcome: invalidated {dropped} cached reply(ies), no caching for {holdOff.TotalMilliseconds:F0}ms");
                return;
            }
            if (dropped > 0)
            {
                _logger.Log("Proxy", "Info", $"{request.Method} {request.Path} invalidated {dropped} cached reply(ies)");
            }
        }
    }
}
