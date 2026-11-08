using http_contracts.Contracts;
using ReverseProxy.Metrics;
using ReverseProxy.Resilience;

namespace ReverseProxy.Routing
{
    // Runtime state of one warehouse node as the proxy sees it: where it is, whether
    // its breaker lets requests through, how many are in flight and how it performs.
    public sealed class Upstream : IDisposable
    {
        private long _successes;
        private long _failures;

        public Upstream(string name, Uri baseUri, CircuitBreaker breaker, ConcurrencyGate gate, int latencyWindowSize)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
            ArgumentNullException.ThrowIfNull(baseUri);
            Name = name;
            BaseUri = baseUri;
            Breaker = breaker;
            Gate = gate;
            Latency = new LatencyWindow(latencyWindowSize);
        }

        public string Name { get; }
        public Uri BaseUri { get; }
        public CircuitBreaker Breaker { get; }
        public ConcurrencyGate Gate { get; }
        public LatencyWindow Latency { get; }

        public void RecordSuccess(double milliseconds)
        {
            Interlocked.Increment(ref _successes);
            Latency.Add(milliseconds);
            Breaker.RecordSuccess();
        }

        public void RecordFailure(double milliseconds)
        {
            Interlocked.Increment(ref _failures);
            Latency.Add(milliseconds);
            Breaker.RecordFailure();
        }

        public UpstreamStateResource Describe() => new()
        {
            Name = Name,
            BaseUri = BaseUri.ToString(),
            BreakerState = Breaker.State.ToString(),
            Successes = Interlocked.Read(ref _successes),
            Failures = Interlocked.Read(ref _failures),
            InFlight = Gate.InFlight,
            Latency = Latency.Summarize(),
        };

        public void Dispose() => Gate.Dispose();
    }
}
