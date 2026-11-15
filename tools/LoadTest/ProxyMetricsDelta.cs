using http_contracts.Contracts;

namespace LoadTest
{
    public sealed record UpstreamDelta(string Name, string BreakerStateAfter, long Successes, long Failures);

    // What the proxy did during one scenario. /metrics is cumulative since the proxy
    // started, so the counters are read before and after and subtracted; that is what
    // makes the scenarios of one run comparable without restarting the proxy.
    public sealed record ProxyMetricsDelta(
        long Requests,
        long CacheHits,
        long CacheMisses,
        double CacheHitRatio,
        long CacheInvalidations,
        long CacheStoresSkipped,
        long UpstreamAttempts,
        long UpstreamFailures,
        long Retries,
        long RetriesSuppressed,
        long BreakerShortCircuits,
        long BulkheadRejections,
        long FailedRequests,
        long ClientConnections,
        double RequestsPerClientConnection,
        IReadOnlyList<UpstreamDelta> Upstreams)
    {
        public static ProxyMetricsDelta? Between(ProxyMetricsResource? before, ProxyMetricsResource? after)
        {
            if (before is null || after is null)
            {
                return null;
            }
            long hits = after.CacheHits - before.CacheHits;
            long misses = after.CacheMisses - before.CacheMisses;
            long requests = after.TotalRequests - before.TotalRequests;
            long connections = after.ClientConnectionsAccepted - before.ClientConnectionsAccepted;
            return new ProxyMetricsDelta(
                Requests: requests,
                CacheHits: hits,
                CacheMisses: misses,
                CacheHitRatio: hits + misses == 0 ? 0 : (double)hits / (hits + misses),
                CacheInvalidations: after.CacheInvalidations - before.CacheInvalidations,
                CacheStoresSkipped: after.CacheStoresSkipped - before.CacheStoresSkipped,
                UpstreamAttempts: after.UpstreamAttempts - before.UpstreamAttempts,
                UpstreamFailures: after.UpstreamFailures - before.UpstreamFailures,
                Retries: after.Retries - before.Retries,
                RetriesSuppressed: after.RetriesSuppressed - before.RetriesSuppressed,
                BreakerShortCircuits: after.BreakerShortCircuits - before.BreakerShortCircuits,
                BulkheadRejections: after.BulkheadRejections - before.BulkheadRejections,
                FailedRequests: after.FailedRequests - before.FailedRequests,
                ClientConnections: connections,
                // With kept-alive connections a scenario opens about one per client, so this
                // is far above 1; without keep-alive it would be 1. No new connection at all
                // means every request rode on connections opened earlier.
                RequestsPerClientConnection: connections == 0 ? requests : (double)requests / connections,
                Upstreams: after.Upstreams.Select(upstream => Upstream(before, upstream)).ToList());
        }

        private static UpstreamDelta Upstream(ProxyMetricsResource before, UpstreamStateResource after)
        {
            UpstreamStateResource? earlier = before.Upstreams.FirstOrDefault(upstream => upstream.Name == after.Name);
            return new UpstreamDelta(
                after.Name,
                after.BreakerState,
                after.Successes - (earlier?.Successes ?? 0),
                after.Failures - (earlier?.Failures ?? 0));
        }
    }
}
