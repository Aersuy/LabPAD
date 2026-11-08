namespace ReverseProxy.Resilience
{
    // Bulkhead: caps how many requests the proxy may have in flight towards one
    // upstream. A slow backend then holds only its own slots instead of soaking up
    // the whole proxy, and the caller learns quickly that it should try elsewhere.
    public sealed class ConcurrencyGate : IDisposable
    {
        private readonly SemaphoreSlim _slots;
        private readonly int _capacity;

        public ConcurrencyGate(int capacity)
        {
            if (capacity < 1)
            {
                throw new ArgumentOutOfRangeException(nameof(capacity), capacity, "At least one slot is required");
            }
            _capacity = capacity;
            _slots = new SemaphoreSlim(capacity, capacity);
        }

        public int Capacity => _capacity;

        public int InFlight => _capacity - _slots.CurrentCount;

        // Null means the gate is saturated: the caller must not send the request.
        // Dispose the returned lease to give the slot back.
        public async Task<IDisposable?> TryEnterAsync(TimeSpan wait, CancellationToken ct)
        {
            if (!await _slots.WaitAsync(wait, ct))
            {
                return null;
            }
            return new Lease(_slots);
        }

        public void Dispose() => _slots.Dispose();

        private sealed class Lease : IDisposable
        {
            private readonly SemaphoreSlim _slots;
            private bool _released;

            public Lease(SemaphoreSlim slots)
            {
                _slots = slots;
            }

            public void Dispose()
            {
                if (_released)
                {
                    return;
                }
                _released = true;
                _slots.Release();
            }
        }
    }
}
