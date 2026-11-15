using ReverseProxy.Caching;
using ReverseProxy.Metrics;
using shared.Logging;

namespace ReverseProxy.Pipeline
{
    // Outermost stage: answers safe reads from the cache and keeps the cache honest.
    // A reply is only reused while it is younger than the TTL, and every write drops
    // the entries it could have made stale.
    //
    // The cache is an optimization, so a backend that is unreachable costs throughput
    // and nothing else: the read is answered by a node and the failure is counted. A
    // failed invalidation is the one case that risks a stale reply elsewhere, so it is
    // logged as an error.
    public sealed class CachingForwarder : IRequestForwarder
    {
        private readonly IRequestForwarder _inner;
        private readonly ResponseCache _cache;
        private readonly ProxyMetrics _metrics;
        private readonly FileLogger _logger;

        // Whether the last cache call failed, so the log carries the transitions and not
        // one line per request: with the backend down, every read fails.
        private volatile bool _backendWasDown;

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

            // The lookup also reports the generation it read under: if a write
            // invalidates while this read is in flight, the reply may be the old value
            // and must not be stored.
            CacheLookup lookup = await LookUpAsync(key);
            if (lookup.Hit is not null)
            {
                _metrics.Count(ProxyEvent.CacheHit);
                return lookup.Hit;
            }
            _metrics.Count(ProxyEvent.CacheMiss);

            ProxyResponse response = await _inner.ForwardAsync(request, ct);
            if (response.IsCacheable && !await TryStoreAsync(key, response, lookup.Generation))
            {
                _metrics.Count(ProxyEvent.CacheStoreSkipped);
            }
            return response;
        }

        private async Task<CacheLookup> LookUpAsync(CacheKey key)
        {
            try
            {
                CacheLookup lookup = await _cache.LookupAsync(key);
                ReportBackendBack();
                return lookup;
            }
            catch (CacheBackendException ex)
            {
                ReportBackendError(ex);
                return CacheLookup.None;
            }
        }

        private async Task<bool> TryStoreAsync(CacheKey key, ProxyResponse response, long observedGeneration)
        {
            try
            {
                return await _cache.StoreAsync(key, response, observedGeneration);
            }
            catch (CacheBackendException ex)
            {
                ReportBackendError(ex);
                return false;
            }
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
                await InvalidateForAsync(request, outcomeKnown);
            }
        }

        private async Task InvalidateForAsync(ProxyRequest request, bool outcomeKnown)
        {
            TimeSpan holdOff = outcomeKnown ? TimeSpan.Zero : _cache.TimeToLive;
            int dropped;
            try
            {
                dropped = await _cache.InvalidateAsync(holdOff);
            }
            catch (CacheBackendException ex)
            {
                ReportFailedInvalidation(request, ex);
                return;
            }
            _metrics.Count(ProxyEvent.CacheInvalidation);
            LogInvalidation(request, outcomeKnown, dropped, holdOff);
        }

        private void LogInvalidation(ProxyRequest request, bool outcomeKnown, int dropped, TimeSpan holdOff)
        {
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

        private void ReportBackendError(CacheBackendException error)
        {
            _metrics.Count(ProxyEvent.CacheBackendError);
            if (_backendWasDown)
            {
                return;
            }
            _backendWasDown = true;
            _logger.Log("Proxy", "Warning",
                $"The cache is now out of the way, every read goes to a node: {error.Message}");
        }

        private void ReportBackendBack()
        {
            if (!_backendWasDown)
            {
                return;
            }
            _backendWasDown = false;
            _logger.Log("Proxy", "Info", "The cache backend answers again");
        }

        // The write happened and the cache was not told, so another instance may still
        // be holding the old value until its TTL runs out.
        private void ReportFailedInvalidation(ProxyRequest request, CacheBackendException error)
        {
            _metrics.Count(ProxyEvent.CacheBackendError);
            _logger.Log("Proxy", "Error",
                $"{request.Method} {request.Path} was not invalidated in the cache: {error.Message}");
        }
    }
}
