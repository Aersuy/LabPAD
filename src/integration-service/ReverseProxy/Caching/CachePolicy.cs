using ReverseProxy.Pipeline;

namespace ReverseProxy.Caching
{
    // What may be cached. An allowlist, not a denylist: GET
    // /subscriptions/{name}/deliveries leases deliveries, so despite being a GET it
    // changes state and a cached reply would break the delivery loop.
    public static class CachePolicy
    {
        // The message family is the only safe read family of the warehouse API.
        private static readonly string[] CacheablePrefixes = ["/messages", "/message"];

        // Every write can change what those reads return (a stored message, or the
        // delivery state of one), so a successful write drops the whole family.
        public const string InvalidationPrefix = "/message";

        public static bool IsCacheable(ProxyRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);
            return request.IsRead && CacheablePrefixes.Any(IsUnder(request.Path));
        }

        private static Func<string, bool> IsUnder(string path) =>
            prefix => path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }
}
