using http_contracts.Configuration;
using StackExchange.Redis;
using System.Net;

namespace ReverseProxy.Configuration
{
    // Everything the proxy needs, parsed and validated once at startup.
    public sealed class ProxySettings
    {
        public required IPAddress BindIp { get; init; }
        public required int BindPort { get; init; }
        public required string LogPath { get; init; }
        public required IReadOnlyList<UpstreamDescriptor> Upstreams { get; init; }

        // Initial state of the cache; it can also be switched at runtime through
        // PUT /proxy/admin/cache, which is how the evidence runs compare with and without.
        public required bool CacheEnabled { get; init; }
        public required TimeSpan CacheTimeToLive { get; init; }

        // Where the cached replies live. The cache is shared, so every proxy instance
        // points at the same Redis; the prefix keeps two stacks on one Redis apart.
        public required string RedisConnection { get; init; }
        public required string RedisKeyPrefix { get; init; }

        // Deadline of one call to the cache backend. Short on purpose: a cache slower
        // than a warehouse node would cost more than it saves.
        public required TimeSpan RedisOperationTimeout { get; init; }

        // Deadline of a single attempt. Short enough that a slow node is abandoned
        // before the client gives up on the proxy.
        public required TimeSpan UpstreamTimeout { get; init; }
        public required int MaxAttempts { get; init; }
        public required TimeSpan BackoffBase { get; init; }
        public required TimeSpan BackoffMax { get; init; }
        public required double JitterFraction { get; init; }

        public required int BreakerFailureThreshold { get; init; }
        public required TimeSpan BreakerOpenDuration { get; init; }

        public required int BulkheadCapacity { get; init; }
        public required TimeSpan BulkheadWait { get; init; }

        // Smart proxy, client side: an idle client connection is kept open this long, so
        // the next request of the same client reuses it (HTTP/1.1 keep-alive).
        public required TimeSpan ClientKeepAlive { get; init; }

        // Cap on simultaneous client connections, 0 for no cap.
        public required int MaxClientConnections { get; init; }

        public required int LatencyWindowSize { get; init; }
        public required int MaxBodyBytes { get; init; }

        public static ProxySettings FromEnvironment(EnvironmentReader environment)
        {
            ArgumentNullException.ThrowIfNull(environment);
            return new ProxySettings
            {
                BindIp = ParseIp(environment.Text("PROXY_BIND_IP", "0.0.0.0")),
                BindPort = environment.Integer("PROXY_BIND_PORT", 7000),
                LogPath = environment.Text("PROXY_LOG_PATH", "proxy.log"),
                Upstreams = ParseUpstreams(environment.List("PROXY_UPSTREAMS")),
                CacheEnabled = ParseSwitch(environment.Text("PROXY_CACHE_ENABLED", "true"), "PROXY_CACHE_ENABLED"),
                CacheTimeToLive = environment.Milliseconds("PROXY_CACHE_TTL_MS", TimeSpan.FromSeconds(5)),
                RedisConnection = ParseRedisConnection(environment.Text("PROXY_REDIS", "redis:6379")),
                RedisKeyPrefix = ParseKeyPrefix(environment.Text("PROXY_REDIS_PREFIX", "proxy:cache")),
                RedisOperationTimeout = environment.Milliseconds(
                    "PROXY_REDIS_TIMEOUT_MS", TimeSpan.FromMilliseconds(200)),
                UpstreamTimeout = environment.Milliseconds("PROXY_UPSTREAM_TIMEOUT_MS", TimeSpan.FromSeconds(2)),
                MaxAttempts = environment.Integer("PROXY_MAX_ATTEMPTS", 3),
                BackoffBase = environment.Milliseconds("PROXY_BACKOFF_BASE_MS", TimeSpan.FromMilliseconds(50)),
                BackoffMax = environment.Milliseconds("PROXY_BACKOFF_MAX_MS", TimeSpan.FromMilliseconds(500)),
                JitterFraction = environment.Number("PROXY_JITTER_FRACTION", 0.5),
                BreakerFailureThreshold = environment.Integer("PROXY_BREAKER_FAILURES", 5),
                BreakerOpenDuration = environment.Milliseconds("PROXY_BREAKER_OPEN_MS", TimeSpan.FromSeconds(5)),
                BulkheadCapacity = environment.Integer("PROXY_BULKHEAD_CAPACITY", 32),
                BulkheadWait = environment.Milliseconds("PROXY_BULKHEAD_WAIT_MS", TimeSpan.FromMilliseconds(100)),
                ClientKeepAlive = environment.Milliseconds("PROXY_CLIENT_KEEPALIVE_MS", TimeSpan.FromSeconds(130)),
                MaxClientConnections = environment.Integer("PROXY_MAX_CLIENT_CONNECTIONS", 0),
                LatencyWindowSize = environment.Integer("PROXY_LATENCY_WINDOW", 4096),
                MaxBodyBytes = environment.Integer("PROXY_MAX_BODY_BYTES", 2 * 1024 * 1024),
            };
        }

        private static bool ParseSwitch(string value, string name)
        {
            if (!bool.TryParse(value.Trim(), out bool parsed))
            {
                throw new InvalidDataException($"{name} must be true or false, not '{value}'");
            }
            return parsed;
        }

        // Parsed by the client library itself, so what is accepted here is exactly
        // what it can connect to later.
        private static string ParseRedisConnection(string value)
        {
            try
            {
                ConfigurationOptions.Parse(value);
            }
            catch (ArgumentException ex)
            {
                throw new InvalidDataException($"PROXY_REDIS is not a Redis endpoint: '{value}'", ex);
            }
            return value;
        }

        // The prefix is wrapped in a hash tag to build the keys, so it carries no
        // braces of its own and no whitespace.
        private static string ParseKeyPrefix(string value)
        {
            if (value.Any(char.IsWhiteSpace) || value.Contains('{') || value.Contains('}'))
            {
                throw new InvalidDataException(
                    $"PROXY_REDIS_PREFIX must not contain whitespace or braces: '{value}'");
            }
            return value;
        }

        private static IPAddress ParseIp(string value)
        {
            if (!IPAddress.TryParse(value, out IPAddress? ip))
            {
                throw new InvalidDataException($"PROXY_BIND_IP is not an IP address: '{value}'");
            }
            return ip;
        }

        private static IReadOnlyList<UpstreamDescriptor> ParseUpstreams(IReadOnlyList<string> entries)
        {
            if (entries.Count == 0)
            {
                throw new InvalidDataException("PROXY_UPSTREAMS is required, e.g. 'dw-1=http://dw-1:7001,dw-2=http://dw-2:7001'");
            }
            return entries.Select(UpstreamDescriptor.Parse).ToList();
        }
    }
}
