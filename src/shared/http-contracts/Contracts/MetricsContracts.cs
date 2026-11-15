namespace http_contracts.Contracts
{
    // Latency distribution of a sample window, in milliseconds.
    public class LatencySummaryResource
    {
        public long Count { get; set; }
        public double MinMs { get; set; }
        public double P50Ms { get; set; }
        public double P95Ms { get; set; }
        public double P99Ms { get; set; }
        public double MaxMs { get; set; }
        public double AvgMs { get; set; }
    }

    // Runtime state of one warehouse upstream as the proxy sees it.
    public class UpstreamStateResource
    {
        public string Name { get; set; } = string.Empty;
        public string BaseUri { get; set; } = string.Empty;
        public string BreakerState { get; set; } = string.Empty;
        public long Successes { get; set; }
        public long Failures { get; set; }
        public int InFlight { get; set; }
        public LatencySummaryResource Latency { get; set; } = new();
    }

    // GET and PUT /proxy/admin/cache: switches the proxy cache on or off at runtime, so
    // the same running stack can be measured with and without it. Only Enabled is read
    // from a PUT body.
    public class CacheSettingsResource
    {
        public bool Enabled { get; set; }
        public long Entries { get; set; }
        public double TimeToLiveMs { get; set; }
    }

    // Reply of GET /metrics on the proxy: the numbers that show whether the
    // degradation stayed controlled while an upstream was slow or down.
    public class ProxyMetricsResource
    {
        public long TotalRequests { get; set; }
        // Smart proxy, client side: TCP connections the clients opened, how many are
        // open now, and how many requests each one carried on average.
        public long ClientConnectionsAccepted { get; set; }
        public long ClientConnectionsOpen { get; set; }
        public double RequestsPerClientConnection { get; set; }
        public long CacheHits { get; set; }
        public long CacheMisses { get; set; }
        public long CacheInvalidations { get; set; }
        public long CacheStoresSkipped { get; set; }
        // Cache operations the backend (Redis) did not answer. While it is unreachable
        // every read is answered by a node, so this number explains a lost hit ratio.
        public long CacheBackendErrors { get; set; }
        public long CachedEntries { get; set; }
        public double CacheHitRatio { get; set; }
        public long UpstreamAttempts { get; set; }
        public long UpstreamFailures { get; set; }
        public long Retries { get; set; }
        public long RetriesSuppressed { get; set; }
        public long BreakerShortCircuits { get; set; }
        public long BulkheadRejections { get; set; }
        public long FailedRequests { get; set; }
        public LatencySummaryResource EndToEnd { get; set; } = new();
        public LatencySummaryResource CacheHitLatency { get; set; } = new();
        public List<UpstreamStateResource> Upstreams { get; set; } = new();
    }
}
