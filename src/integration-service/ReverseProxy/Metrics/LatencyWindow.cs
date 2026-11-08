using http_contracts.Contracts;
using http_contracts.Metrics;

namespace ReverseProxy.Metrics
{
    // Last N latency samples, in milliseconds. A ring buffer keeps the memory bounded
    // under load; the lock makes it safe for the concurrently served requests.
    public sealed class LatencyWindow
    {
        private readonly double[] _samples;
        private readonly Lock _lock = new();
        private int _next;
        private int _count;

        public LatencyWindow(int capacity)
        {
            if (capacity < 1)
            {
                throw new ArgumentOutOfRangeException(nameof(capacity), capacity, "The window needs at least one slot");
            }
            _samples = new double[capacity];
        }

        public void Add(double milliseconds)
        {
            lock (_lock)
            {
                _samples[_next] = milliseconds;
                _next = (_next + 1) % _samples.Length;
                _count = Math.Min(_count + 1, _samples.Length);
            }
        }

        public double[] Snapshot()
        {
            lock (_lock)
            {
                return _samples.Take(_count).ToArray();
            }
        }

        public LatencySummaryResource Summarize() => Percentiles.Summarize(Snapshot());
    }
}
