using ReverseProxy.Caching;

namespace UnitTests.Http
{
    // The cache store of the tests. It keeps the same shape as the Redis one - entries
    // and a per generation index, each with its own expiry, a generation counter and a
    // hold off deadline - so the semantics the proxy depends on are exercised without a
    // container, on a clock the test controls.
    public sealed class FakeCacheStore : ICacheStore
    {
        private readonly Dictionary<string, Entry> _entries = [];
        private readonly Dictionary<long, Index> _indexes = [];
        private readonly TimeProvider _clock;
        private readonly object _gate = new();

        private long _generation;
        private DateTimeOffset _holdOffUntil = DateTimeOffset.MinValue;

        public FakeCacheStore(TimeProvider clock)
        {
            _clock = clock;
        }

        // While true every call fails the way an unreachable backend does.
        public bool IsFailing { get; set; }

        public Task<StoredReply> GetAsync(string entryId)
        {
            ThrowIfFailing("read");
            lock (_gate)
            {
                return Task.FromResult(new StoredReply(Read(_generation, entryId), _generation));
            }
        }

        public Task<bool> StoreAsync(string entryId, byte[] payload, TimeSpan timeToLive, long observedGeneration)
        {
            ThrowIfFailing("store");
            lock (_gate)
            {
                if (observedGeneration != _generation || IsHoldingOff())
                {
                    return Task.FromResult(false);
                }
                DateTimeOffset expiresAt = _clock.GetUtcNow() + timeToLive;
                _entries[EntryKey(_generation, entryId)] = new Entry(payload, expiresAt);
                Remember(_generation, EntryKey(_generation, entryId), expiresAt);
                return Task.FromResult(true);
            }
        }

        public Task<int> InvalidateAsync(TimeSpan holdOff)
        {
            ThrowIfFailing("invalidation");
            lock (_gate)
            {
                long previous = _generation++;
                int dropped = Drop(previous);
                ExtendHoldOff(holdOff);
                return Task.FromResult(dropped);
            }
        }

        public Task<long> CountAsync()
        {
            ThrowIfFailing("count");
            lock (_gate)
            {
                return Task.FromResult(LiveKeys(_generation).LongCount());
            }
        }

        private byte[]? Read(long generation, string entryId)
        {
            string key = EntryKey(generation, entryId);
            if (!_entries.TryGetValue(key, out Entry? entry))
            {
                return null;
            }
            if (HasExpired(entry.ExpiresAt))
            {
                _entries.Remove(key);
                return null;
            }
            return entry.Payload;
        }

        private void Remember(long generation, string key, DateTimeOffset expiresAt)
        {
            if (!_indexes.TryGetValue(generation, out Index? index) || HasExpired(index.ExpiresAt))
            {
                index = new Index([], expiresAt);
                _indexes[generation] = index;
            }
            index.Members.Add(key);
            _indexes[generation] = index with { ExpiresAt = expiresAt };
        }

        // Only the entries that were still live count as dropped, the way UNLINK only
        // reports the keys it actually removed.
        private int Drop(long generation)
        {
            string[] live = [.. LiveKeys(generation)];
            foreach (string key in live)
            {
                _entries.Remove(key);
            }
            _indexes.Remove(generation);
            return live.Length;
        }

        private IEnumerable<string> LiveKeys(long generation)
        {
            if (!_indexes.TryGetValue(generation, out Index? index) || HasExpired(index.ExpiresAt))
            {
                return [];
            }
            return index.Members.Where(key => _entries.TryGetValue(key, out Entry? entry) && !HasExpired(entry.ExpiresAt));
        }

        private void ExtendHoldOff(TimeSpan holdOff)
        {
            if (holdOff <= TimeSpan.Zero)
            {
                return;
            }
            DateTimeOffset until = _clock.GetUtcNow() + holdOff;
            if (until > _holdOffUntil)
            {
                _holdOffUntil = until;
            }
        }

        private bool IsHoldingOff() => _clock.GetUtcNow() < _holdOffUntil;

        private bool HasExpired(DateTimeOffset expiresAt) => _clock.GetUtcNow() >= expiresAt;

        private void ThrowIfFailing(string operation)
        {
            if (IsFailing)
            {
                throw new CacheBackendException(
                    $"The fake cache store refused the {operation}", new IOException("unreachable"));
            }
        }

        private static string EntryKey(long generation, string entryId) => $"g{generation}:e:{entryId}";

        private sealed record Entry(byte[] Payload, DateTimeOffset ExpiresAt);

        private sealed record Index(HashSet<string> Members, DateTimeOffset ExpiresAt);
    }
}
