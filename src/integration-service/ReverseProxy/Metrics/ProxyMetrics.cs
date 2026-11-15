using http_contracts.Contracts;

namespace ReverseProxy.Metrics
{
    public enum ProxyEvent
    {
        Request,
        CacheHit,
        CacheMiss,
        CacheInvalidation,
        // A read whose reply was not stored because a write invalidated the cache
        // while the read was in flight (or the cache was holding off after one).
        CacheStoreSkipped,
        UpstreamAttempt,
        UpstreamFailure,
        Retry,
        // A failed attempt that was not retried because the request leases (see RetryPolicy).
        RetrySuppressed,
        BreakerShortCircuit,
        BulkheadRejection,
        FailedRequest,
        // A TCP connection accepted from a client.
        ClientConnection,
        // A read, a store or an invalidation the cache backend did not answer: it was
        // unreachable or too slow. The cache is an optimization, so the request is
        // answered by a node instead.
        CacheBackendError,
    }

    // What the proxy did, counted per event and measured per request. Read by
    // GET /metrics: these are the numbers that show whether the degradation stayed
    // controlled while an upstream was slow or down.
    public sealed class ProxyMetrics
    {
        private readonly long[] _counters = new long[Enum.GetValues<ProxyEvent>().Length];

        public ProxyMetrics(int latencyWindowSize)
        {
            EndToEnd = new LatencyWindow(latencyWindowSize);
            CacheHitLatency = new LatencyWindow(latencyWindowSize);
        }

        // Latency the client saw, including cache hits, retries and backoff waits.
        public LatencyWindow EndToEnd { get; }

        // Latency of the requests served from the cache, kept apart so a high hit
        // ratio does not hide what the upstreams actually cost.
        public LatencyWindow CacheHitLatency { get; }

        private long _openClientConnections;

        public void Count(ProxyEvent proxyEvent) => Interlocked.Increment(ref _counters[(int)proxyEvent]);

        // Called by the Kestrel connection middleware, once per client TCP connection.
        // Requests divided by connections shows whether the clients' connections are
        // really kept and reused (smart proxy, client side).
        public void ClientConnectionOpened()
        {
            Count(ProxyEvent.ClientConnection);
            Interlocked.Increment(ref _openClientConnections);
        }

        public void ClientConnectionClosed() => Interlocked.Decrement(ref _openClientConnections);

        public long OpenClientConnections => Interlocked.Read(ref _openClientConnections);

        public long Read(ProxyEvent proxyEvent) => Interlocked.Read(ref _counters[(int)proxyEvent]);

        public LatencySummaryResource SummarizeEndToEnd() => EndToEnd.Summarize();

        public LatencySummaryResource SummarizeCacheHits() => CacheHitLatency.Summarize();
    }
}
