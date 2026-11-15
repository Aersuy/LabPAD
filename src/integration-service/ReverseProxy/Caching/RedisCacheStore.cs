using StackExchange.Redis;

namespace ReverseProxy.Caching
{
    // The cached replies, in Redis, so every proxy instance shares them and one write
    // invalidates for all of them.
    //
    // Layout, with the configured prefix wrapped in a hash tag so every key stays in
    // one slot (and a cluster would keep them together):
    //
    //   {prefix}:gen                 the invalidation generation
    //   {prefix}:holdoff             present => nothing may be stored (uncertain write)
    //   {prefix}:g<gen>:e:<id>       one reply, with the TTL as its expiry
    //   {prefix}:g<gen>:keys         the entries of that generation, same expiry
    //
    // The generation is part of the entry keys, so an invalidation is one INCR plus an
    // UNLINK of what the previous generation held: no KEYS, no SCAN. Each operation is
    // one script, because the generation check and the write have to be atomic.
    //
    // Only the generation key has no expiry, which is why Redis is configured to evict
    // volatile keys only: losing the generation would make an entry of an older one look
    // current again.
    public sealed class RedisCacheStore : ICacheStore
    {
        // Returns the generation the reply was read under, so the caller can hand it
        // back to the store and have the store refuse a reply that became stale.
        private const string ReadScript = """
            local generation = redis.call('GET', KEYS[1]) or '0'
            local payload = redis.call('GET', ARGV[1] .. ':g' .. generation .. ':e:' .. ARGV[2])
            if not payload then payload = '' end
            return { tonumber(generation), payload }
            """;

        private const string StoreScript = """
            local generation = redis.call('GET', KEYS[1]) or '0'
            if generation ~= ARGV[5] then return 0 end
            if redis.call('EXISTS', KEYS[2]) == 1 then return 0 end
            local entry = ARGV[1] .. ':g' .. generation .. ':e:' .. ARGV[2]
            local index = ARGV[1] .. ':g' .. generation .. ':keys'
            redis.call('SET', entry, ARGV[3], 'PX', ARGV[4])
            redis.call('SADD', index, entry)
            redis.call('PEXPIRE', index, ARGV[4])
            return 1
            """;

        // The generation moves first, so a read already in flight cannot store the reply
        // it got before this write. The hold off only ever moves forward, so a later
        // shorter one never shortens an earlier longer one.
        private const string InvalidateScript = """
            local previous = redis.call('GET', KEYS[1]) or '0'
            redis.call('INCR', KEYS[1])
            local index = ARGV[1] .. ':g' .. previous .. ':keys'
            local members = redis.call('SMEMBERS', index)
            local dropped = 0
            for start = 1, #members, 256 do
                local chunk = {}
                for offset = start, math.min(start + 255, #members) do
                    chunk[#chunk + 1] = members[offset]
                end
                dropped = dropped + redis.call('UNLINK', unpack(chunk))
            end
            redis.call('UNLINK', index)
            local holdOff = tonumber(ARGV[2])
            if holdOff > 0 and redis.call('PTTL', KEYS[2]) < holdOff then
                redis.call('SET', KEYS[2], '1', 'PX', holdOff)
            end
            return dropped
            """;

        // The index may name entries whose own expiry has already passed, so they are
        // counted one by one. Off the hot path: only GET /metrics and the admin reply.
        private const string CountScript = """
            local generation = redis.call('GET', KEYS[1]) or '0'
            local members = redis.call('SMEMBERS', ARGV[1] .. ':g' .. generation .. ':keys')
            local live = 0
            for position = 1, #members do
                if redis.call('EXISTS', members[position]) == 1 then live = live + 1 end
            end
            return live
            """;

        private readonly IConnectionMultiplexer _redis;
        private readonly string _prefix;

        public RedisCacheStore(IConnectionMultiplexer redis, string keyPrefix)
        {
            ArgumentNullException.ThrowIfNull(redis);
            ArgumentException.ThrowIfNullOrWhiteSpace(keyPrefix);
            _redis = redis;
            _prefix = $"{{{keyPrefix}}}";
        }

        public async Task<StoredReply> GetAsync(string entryId)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(entryId);
            RedisResult result = await EvaluateAsync("read", ReadScript, [GenerationKey], [_prefix, entryId]);
            RedisResult[] parts = (RedisResult[])result!;
            byte[] payload = (byte[])parts[1]!;
            return new StoredReply(payload.Length == 0 ? null : payload, (long)parts[0]);
        }

        public async Task<bool> StoreAsync(
            string entryId, byte[] payload, TimeSpan timeToLive, long observedGeneration)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(entryId);
            ArgumentNullException.ThrowIfNull(payload);
            RedisResult result = await EvaluateAsync(
                "store",
                StoreScript,
                [GenerationKey, HoldOffKey],
                [_prefix, entryId, payload, Milliseconds(timeToLive), observedGeneration]);
            return (long)result == 1;
        }

        public async Task<int> InvalidateAsync(TimeSpan holdOff)
        {
            RedisResult result = await EvaluateAsync(
                "invalidation", InvalidateScript, [GenerationKey, HoldOffKey], [_prefix, Milliseconds(holdOff)]);
            return (int)result;
        }

        public async Task<long> CountAsync()
        {
            RedisResult result = await EvaluateAsync("count", CountScript, [GenerationKey], [_prefix]);
            return (long)result;
        }

        private RedisKey GenerationKey => $"{_prefix}:gen";

        private RedisKey HoldOffKey => $"{_prefix}:holdoff";

        private static long Milliseconds(TimeSpan span) => (long)Math.Max(span.TotalMilliseconds, 0);

        // The reply of a Redis that has no room left and nothing it is allowed to evict.
        // Every other server error is a bug in the scripts above and is left to surface.
        private static bool IsOutOfMemory(RedisServerException error) =>
            error.Message.StartsWith("OOM ", StringComparison.Ordinal);

        // A backend that is down or slow is reported as such and never as a failure of
        // the request: the caller answers from a node instead. A script error is a bug
        // in this class and is left to propagate.
        private async Task<RedisResult> EvaluateAsync(
            string operation, string script, RedisKey[] keys, RedisValue[] values)
        {
            // While the connection is down the call is not even attempted: queued or
            // not, it would only end in the same failure one timeout later, and a read
            // that waits for a dead cache is slower than the node it was avoiding.
            if (!_redis.IsConnected)
            {
                throw new CacheBackendException(
                    $"The cache backend is not connected, the {operation} was not attempted",
                    new IOException("no connection to the cache backend"));
            }
            try
            {
                return await _redis.GetDatabase().ScriptEvaluateAsync(script, keys, values);
            }
            catch (RedisConnectionException ex)
            {
                throw new CacheBackendException($"The cache backend refused the {operation}: {ex.Message}", ex);
            }
            catch (RedisTimeoutException ex)
            {
                throw new CacheBackendException($"The cache backend timed out on the {operation}: {ex.Message}", ex);
            }
            catch (RedisServerException ex) when (IsOutOfMemory(ex))
            {
                throw new CacheBackendException($"The cache backend is full, it refused the {operation}", ex);
            }
        }
    }
}
