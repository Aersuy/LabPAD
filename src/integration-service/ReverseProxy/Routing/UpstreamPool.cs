namespace ReverseProxy.Routing
{
    // The warehouse nodes behind the proxy. Load balancing is round robin: each
    // request starts at the next node, and the rest of the rotation is the failover
    // order, so one node being down only costs the first attempt.
    public sealed class UpstreamPool : IDisposable
    {
        private readonly Upstream[] _upstreams;
        private long _cursor = -1;

        public UpstreamPool(IEnumerable<Upstream> upstreams)
        {
            ArgumentNullException.ThrowIfNull(upstreams);
            _upstreams = upstreams.ToArray();
            if (_upstreams.Length == 0)
            {
                throw new ArgumentException("The proxy needs at least one upstream", nameof(upstreams));
            }
        }

        public IReadOnlyList<Upstream> All => _upstreams;

        public IReadOnlyList<Upstream> Rotation() =>
            RoundRobin.Rotate(_upstreams, Interlocked.Increment(ref _cursor) & long.MaxValue);

        public void Dispose()
        {
            foreach (Upstream upstream in _upstreams)
            {
                upstream.Dispose();
            }
        }
    }
}
