using ReverseProxy.Pipeline;
using System.Collections.Concurrent;

namespace ReverseProxy.Caching
{
    // Replies the proxy may answer with on its own. The temporary nature of the cache
    // is the TTL: an entry older than the TTL is dropped instead of being served, so a
    // stale reply is never sent. A write invalidates the affected entries immediately.
    public sealed class ResponseCache
    {
        private readonly ConcurrentDictionary<CacheKey, CacheEntry> _entries = new();
        private readonly TimeSpan _timeToLive;
        private readonly int _maxEntries;
        private readonly TimeProvider _clock;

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

        public bool TryGet(CacheKey key, out ProxyResponse? response)
        {
            response = null;
            if (!_entries.TryGetValue(key, out CacheEntry? entry))
            {
                return false;
            }
            if (IsExpired(entry))
            {
                _entries.TryRemove(new KeyValuePair<CacheKey, CacheEntry>(key, entry));
                return false;
            }
            response = entry.Response.AsCacheHit();
            return true;
        }

        public void Store(CacheKey key, ProxyResponse response)
        {
            ArgumentNullException.ThrowIfNull(response);
            MakeRoomFor(key);
            _entries[key] = new CacheEntry(response, _clock.GetUtcNow() + _timeToLive);
        }

        // Returns how many entries were dropped, which is what the metrics report.
        public int Invalidate(string pathPrefix)
        {
            ArgumentNullException.ThrowIfNull(pathPrefix);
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
                if (IsExpired(entry.Value))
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

        private sealed record CacheEntry(ProxyResponse Response, DateTimeOffset ExpiresAt);
    }
}
