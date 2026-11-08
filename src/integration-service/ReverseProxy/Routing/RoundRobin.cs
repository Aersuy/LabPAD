namespace ReverseProxy.Routing
{
    // Pure rotation used by the load balancer: the caller owns the cursor,
    // this only decides the order the upstreams are tried in.
    public static class RoundRobin
    {
        // Returns items starting at start (modulo the count) and wrapping around, so
        // consecutive calls with an increasing cursor spread the load evenly and every
        // upstream stays reachable as a failover target.
        public static IReadOnlyList<T> Rotate<T>(IReadOnlyList<T> items, long start)
        {
            ArgumentNullException.ThrowIfNull(items);
            if (start < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(start), start, "The cursor must not be negative");
            }
            int count = items.Count;
            var ordered = new T[count];
            for (int offset = 0; offset < count; offset++)
            {
                ordered[offset] = items[(int)((start + offset) % count)];
            }
            return ordered;
        }
    }
}
