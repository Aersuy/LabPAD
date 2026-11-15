using ReverseProxy.Pipeline;

namespace ReverseProxy.Caching
{
    // What a lookup found: the reply, or none, and the invalidation generation it was
    // read under. The generation goes back to StoreAsync, which is how a reply that
    // became stale while it was being read is refused.
    public sealed record CacheLookup(ProxyResponse? Hit, long Generation)
    {
        // No generation was observed, so nothing read under it may be stored: the cache
        // is switched off, or its backend did not answer.
        public static CacheLookup None { get; } = new(null, ResponseCache.UnknownGeneration);
    }

    // Replies the proxy may answer with on its own. The temporary nature of the cache is
    // the TTL: an entry older than the TTL is dropped instead of being served, so a
    // stale reply is never sent. A write invalidates the affected entries immediately.
    //
    // The entries live in the store (Redis), shared by every proxy instance; this class
    // owns the policy: what the TTL is, what may be stored, and what being switched off
    // means. Serialization is in ResponseCacheCodec, atomicity in the store.
    public sealed class ResponseCache
    {
        // Returned instead of a generation when none was observed.
        public const long UnknownGeneration = -1;

        private readonly ICacheStore _store;
        private readonly TimeSpan _timeToLive;

        // Switched at runtime by PUT /proxy/admin/cache, so the same running stack can be
        // measured with and without the cache. Off means every read goes to a node.
        private volatile bool _enabled;

        public ResponseCache(ICacheStore store, TimeSpan timeToLive, bool enabled)
        {
            ArgumentNullException.ThrowIfNull(store);
            if (timeToLive <= TimeSpan.Zero)
            {
                throw new ArgumentOutOfRangeException(nameof(timeToLive), timeToLive, "The TTL must be positive");
            }
            _store = store;
            _timeToLive = timeToLive;
            _enabled = enabled;
        }

        public bool Enabled => _enabled;

        public TimeSpan TimeToLive => _timeToLive;

        public async Task<CacheLookup> LookupAsync(CacheKey key)
        {
            if (!_enabled)
            {
                return CacheLookup.None;
            }
            StoredReply stored = await _store.GetAsync(key.StableId);
            return new CacheLookup(ResponseCacheCodec.Decode(stored.Payload)?.AsCacheHit(), stored.Generation);
        }

        // False when the reply was not stored: no generation was observed, a write
        // invalidated after it was, or the store is holding off after an uncertain write.
        public async Task<bool> StoreAsync(CacheKey key, ProxyResponse response, long observedGeneration)
        {
            ArgumentNullException.ThrowIfNull(response);
            if (!_enabled || observedGeneration == UnknownGeneration)
            {
                return false;
            }
            return await _store.StoreAsync(
                key.StableId, ResponseCacheCodec.Encode(response), _timeToLive, observedGeneration);
        }

        // Returns how many entries were dropped, which is what the metrics report.
        // holdOff > 0 also refuses to store anything for that long: used when a write
        // ended without a known outcome (timeout, 5xx, client gone).
        public Task<int> InvalidateAsync(TimeSpan holdOff) => _store.InvalidateAsync(holdOff);

        // Switching the cache off drops what it holds, for every instance: the entries
        // are shared, so leaving them behind would let another instance serve them.
        public async Task SetEnabledAsync(bool enabled)
        {
            _enabled = enabled;
            if (!enabled)
            {
                await _store.InvalidateAsync(TimeSpan.Zero);
            }
        }

        public Task<long> CountAsync() => _store.CountAsync();
    }
}
