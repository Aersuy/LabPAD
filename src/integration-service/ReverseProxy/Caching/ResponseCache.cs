using ReverseProxy.Pipeline;
using System.Collections.Concurrent;

namespace ReverseProxy.Caching
{
    // Replies the proxy may answer with on its own. The temporary nature of the cache
    // is the TTL: an entry older than the TTL is dropped instead of being served, so a
    // stale reply is never sent. A write invalidates the affected entries immediately.
    //
    // Invalidation is guarded by a generation counter. A read records the generation
    // before it is forwarded and its reply is only stored, and later only served, if no
    // invalidation happened in between. Without it a GET that started before a PUT
    // could put the old reply back into the cache after the PUT had invalidated it,
    // and that stale reply would then be served until its TTL ran out.
    //
    // The generation is global, not per path: every cacheable path is under the one
    // invalidation family (see CachePolicy), so a write makes the whole cache stale.
    public sealed class ResponseCache
    {
        private readonly ConcurrentDictionary<CacheKey, CacheEntry> _entries = new();
        private readonly TimeSpan _timeToLive;
        private readonly int _maxEntries;
        private readonly TimeProvider _clock;

        private long _generation;

        // UTC ticks before which nothing is stored. Set when a write ended without a
        // known outcome: the warehouse may still apply it after the proxy gave up, so
        // any reply read in the meantime could be the old value.
        private long _noStoreUntilTicks;

        // Switched at runtime by PUT /proxy/admin/cache, so the same running stack can be
        // measured with and without the cache. Off means every read goes to a node.
        private volatile bool _enabled = true;

        public ResponseCache(TimeSpan timeToLive, int maxEntries, TimeProvider clock)
        {
            if (timeToLive <= TimeSpan.Zero)
            {
                throw new ArgumentOutOfRangeException(nameof(timeToLive), timeToLive, "The TTL must be positive");
            }
            if (maxEntries < 1)
            {
                throw new ArgumentOutOfRangeException(nameof(maxEntries), maxEntries, "The cache needs room for one entry");
            }
            _timeToLive = timeToLive;
            _maxEntries = maxEntries;
            _clock = clock;
        }

        public int Count => _entries.Count;

        public TimeSpan TimeToLive => _timeToLive;

        // Read it before forwarding a cacheable request and hand it back to Store.
        public long Generation => Interlocked.Read(ref _generation);

        public bool Enabled
        {
            get => _enabled;
            set
            {
                _enabled = value;
                if (!value)
                {
                    Clear();
                }
            }
        }

        public bool TryGet(CacheKey key, out ProxyResponse? response)
        {
            response = null;
            if (!_enabled || !_entries.TryGetValue(key, out CacheEntry? entry))
            {
                return false;
            }
            if (IsExpired(entry) || entry.Generation != Generation)
            {
                _entries.TryRemove(new KeyValuePair<CacheKey, CacheEntry>(key, entry));
                return false;
            }
            response = entry.Response.AsCacheHit();
            return true;
        }

        // For callers that read and store with nothing in between.
        public bool Store(CacheKey key, ProxyResponse response) => Store(key, response, Generation);

        // Returns false when the reply was not stored because the cache was invalidated
        // after observedGeneration was read, or is holding off after an uncertain write.
        // An invalidation that slips in between the check and the write below still
        // wins: the entry keeps the old generation and TryGet refuses it.
        public bool Store(CacheKey key, ProxyResponse response, long observedGeneration)
        {
            ArgumentNullException.ThrowIfNull(response);
            if (!_enabled || observedGeneration != Generation || IsHoldingOff())
            {
                return false;
            }
            MakeRoomFor(key);
            _entries[key] = new CacheEntry(response, _clock.GetUtcNow() + _timeToLive, observedGeneration);
            return true;
        }

        // Returns how many entries were dropped, which is what the metrics report.
        public int Invalidate(string pathPrefix) => Invalidate(pathPrefix, TimeSpan.Zero);

        // holdOff > 0 also refuses to store anything for that long: used when a write
        // ended without a known outcome (timeout, 5xx, client gone).
        public int Invalidate(string pathPrefix, TimeSpan holdOff)
        {
            ArgumentNullException.ThrowIfNull(pathPrefix);
            // The generation moves first, so a read already in flight cannot store
            // the reply it got before this write.
            Interlocked.Increment(ref _generation);
            if (holdOff > TimeSpan.Zero)
            {
                ExtendHoldOff(_clock.GetUtcNow() + holdOff);
            }
            int removed = 0;
            foreach (CacheKey key in _entries.Keys)
            {
                if (key.Path.StartsWith(pathPrefix, StringComparison.OrdinalIgnoreCase) && _entries.TryRemove(key, out _))
                {
                    removed++;
                }
            }
            return removed;
        }

        public void Clear()
        {
            Interlocked.Increment(ref _generation);
            _entries.Clear();
        }

        private bool IsHoldingOff() => _clock.GetUtcNow().UtcTicks < Interlocked.Read(ref _noStoreUntilTicks);

        // Only ever moves forward, so two overlapping uncertain writes keep the later end.
        private void ExtendHoldOff(DateTimeOffset until)
        {
            long ticks = until.UtcTicks;
            long current = Interlocked.Read(ref _noStoreUntilTicks);
            while (ticks > current)
            {
                long seen = Interlocked.CompareExchange(ref _noStoreUntilTicks, ticks, current);
                if (seen == current)
                {
                    return;
                }
                current = seen;
            }
        }

        private bool IsExpired(CacheEntry entry) => _clock.GetUtcNow() >= entry.ExpiresAt;

        // Expired entries are dropped first; if the cache is still full the entry that
        // expires soonest makes way, because it has the least value left.
        private void MakeRoomFor(CacheKey key)
        {
            if (_entries.Count < _maxEntries || _entries.ContainsKey(key))
            {
                return;
            }
            RemoveExpired();
            if (_entries.Count < _maxEntries)
            {
                return;
            }
            RemoveEarliestExpiring();
        }

        private void RemoveExpired()
        {
            foreach (KeyValuePair<CacheKey, CacheEntry> entry in _entries)
            {
                if (IsExpired(entry.Value) || entry.Value.Generation != Generation)
                {
                    _entries.TryRemove(entry);
                }
            }
        }

        private void RemoveEarliestExpiring()
        {
            KeyValuePair<CacheKey, CacheEntry>[] snapshot = _entries.ToArray();
            if (snapshot.Length == 0)
            {
                return;
            }
            KeyValuePair<CacheKey, CacheEntry> oldest = snapshot.MinBy(entry => entry.Value.ExpiresAt);
            _entries.TryRemove(oldest);
        }

        private sealed record CacheEntry(ProxyResponse Response, DateTimeOffset ExpiresAt, long Generation);
    }
}
