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

        // Counting the entries is the only part that leaves the process, so it happens
        // here, at the top, and the groups of numbers below are filled from memory.
        public async Task<ProxyMetricsResource> ReportAsync()
        {
            long cachedEntries = await CountEntriesAsync();
            ProxyMetricsResource report = DescribeTraffic();
            DescribeCache(report, cachedEntries);
            DescribeResilience(report);
            return report;
        }

        // Zero when the backend did not answer: /metrics has to stay readable exactly
        // when the cache is down, because that is when these numbers are being read.
        // The attempt is counted, so a zero next to a rising CacheBackendErrors reads
        // as "unknown" rather than as "empty".
        private async Task<long> CountEntriesAsync()
        {
            try
            {
                return await _cache.CountAsync();
            }
            catch (CacheBackendException)
            {
                _metrics.Count(ProxyEvent.CacheBackendError);
                return 0;
            }
        }

        private ProxyMetricsResource DescribeTraffic()
        {
            long requests = _metrics.Read(ProxyEvent.Request);
            long connections = _metrics.Read(ProxyEvent.ClientConnection);
            return new ProxyMetricsResource
            {
                TotalRequests = requests,
                ClientConnectionsAccepted = connections,
                ClientConnectionsOpen = _metrics.OpenClientConnections,
                RequestsPerClientConnection = connections == 0 ? 0 : (double)requests / connections,
                EndToEnd = _metrics.SummarizeEndToEnd(),
                CacheHitLatency = _metrics.SummarizeCacheHits(),
                Upstreams = _pool.All.Select(upstream => upstream.Describe()).ToList(),
            };
        }

        private void DescribeCache(ProxyMetricsResource report, long cachedEntries)
        {
            long hits = _metrics.Read(ProxyEvent.CacheHit);
            long misses = _metrics.Read(ProxyEvent.CacheMiss);
            report.CacheHits = hits;
            report.CacheMisses = misses;
            report.CacheInvalidations = _metrics.Read(ProxyEvent.CacheInvalidation);
            report.CacheStoresSkipped = _metrics.Read(ProxyEvent.CacheStoreSkipped);
            report.CacheBackendErrors = _metrics.Read(ProxyEvent.CacheBackendError);
            report.CachedEntries = cachedEntries;
            report.CacheHitRatio = HitRatio(hits, misses);
        }

        private void DescribeResilience(ProxyMetricsResource report)
        {
            report.UpstreamAttempts = _metrics.Read(ProxyEvent.UpstreamAttempt);
            report.UpstreamFailures = _metrics.Read(ProxyEvent.UpstreamFailure);
            report.Retries = _metrics.Read(ProxyEvent.Retry);
            report.RetriesSuppressed = _metrics.Read(ProxyEvent.RetrySuppressed);
            report.BreakerShortCircuits = _metrics.Read(ProxyEvent.BreakerShortCircuit);
            report.BulkheadRejections = _metrics.Read(ProxyEvent.BulkheadRejection);
            report.FailedRequests = _metrics.Read(ProxyEvent.FailedRequest);
        }

        private static double HitRatio(long hits, long misses)
        {
            long lookups = hits + misses;
            return lookups == 0 ? 0 : (double)hits / lookups;
        }
    }
}
