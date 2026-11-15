using System.Security.Cryptography;
using System.Text;

namespace ReverseProxy.Caching
{
    // Identity of a cached reply. The representation is part of the key: the same
    // resource asked for as XML must not be answered with the cached JSON.
    public readonly record struct CacheKey(string Path, string Query, string Accept)
    {
        public static CacheKey Create(string path, string query, string accept)
        {
            ArgumentNullException.ThrowIfNull(path);
            return new CacheKey(path, NormalizeQuery(query), NormalizeAccept(accept));
        }

        // The same identity, as one short safe token: the name of the entry in the
        // store. Hashed rather than spelled out, because a path carries whatever the
        // client sent and the store has its own rules about key contents.
        public string StableId =>
            Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{Path}\n{Query}\n{Accept}")));

        // Parameter order is not part of the identity of a resource, so the pairs are
        // sorted: ?offset=0&limit=5 and ?limit=5&offset=0 hit the same entry.
        private static string NormalizeQuery(string? query) =>
            string.Join('&', (query ?? string.Empty)
                .TrimStart('?')
                .Split('&', StringSplitOptions.RemoveEmptyEntries)
                .OrderBy(pair => pair, StringComparer.Ordinal));

        private static string NormalizeAccept(string? accept) =>
            (accept ?? string.Empty).Trim().ToLowerInvariant();
    }
}
