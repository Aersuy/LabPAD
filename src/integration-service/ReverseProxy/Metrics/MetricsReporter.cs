using http_contracts.Contracts;
using ReverseProxy.Caching;
using ReverseProxy.Routing;

namespace ReverseProxy.Metrics
{
    // Builds the reply of GET /metrics out of the counters, the latency windows and
    // the current state of every upstream.
    public sealed class MetricsReporter
    {
        private readonly ProxyMetrics _metrics;
        private readonly UpstreamPool _pool;
        private readonly ResponseCache _cache;

        public MetricsReporter(ProxyMetrics metrics, UpstreamPool pool, ResponseCache cache)
        {
            _metrics = metrics;
            _pool = pool;
            _cache = cache;
        }

        public ProxyMetricsResource Report()
        {
            long hits = _metrics.Read(ProxyEvent.CacheHit);
            long misses = _metrics.Read(ProxyEvent.CacheMiss);
            long requests = _metrics.Read(ProxyEvent.Request);
            long connections = _metrics.Read(ProxyEvent.ClientConnection);
            return new ProxyMetricsResource
            {
                TotalRequests = requests,
                ClientConnectionsAccepted = connections,
                ClientConnectionsOpen = _metrics.OpenClientConnections,
                RequestsPerClientConnection = connections == 0 ? 0 : (double)requests / connections,
                CacheHits = hits,
                CacheMisses = misses,
                CacheInvalidations = _metrics.Read(ProxyEvent.CacheInvalidation),
                CacheStoresSkipped = _metrics.Read(ProxyEvent.CacheStoreSkipped),
                CachedEntries = _cache.Count,
                CacheHitRatio = HitRatio(hits, misses),
                UpstreamAttempts = _metrics.Read(ProxyEvent.UpstreamAttempt),
                UpstreamFailures = _metrics.Read(ProxyEvent.UpstreamFailure),
                Retries = _metrics.Read(ProxyEvent.Retry),
                RetriesSuppressed = _metrics.Read(ProxyEvent.RetrySuppressed),
                BreakerShortCircuits = _metrics.Read(ProxyEvent.BreakerShortCircuit),
                BulkheadRejections = _metrics.Read(ProxyEvent.BulkheadRejection),
                FailedRequests = _metrics.Read(ProxyEvent.FailedRequest),
                EndToEnd = _metrics.SummarizeEndToEnd(),
                CacheHitLatency = _metrics.SummarizeCacheHits(),
                Upstreams = _pool.All.Select(upstream => upstream.Describe()).ToList(),
            };
        }

        private static double HitRatio(long hits, long misses)
        {
            long lookups = hits + misses;
            return lookups == 0 ? 0 : (double)hits / lookups;
        }
    }
}
