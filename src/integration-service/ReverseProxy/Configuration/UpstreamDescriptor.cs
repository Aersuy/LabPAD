namespace ReverseProxy.Configuration
{
    // One configured warehouse node: "name=http://host:port", or just the address,
    // in which case the host becomes the name.
    public sealed record UpstreamDescriptor(string Name, Uri BaseUri)
    {
        public static UpstreamDescriptor Parse(string entry)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(entry);
            (string name, string address) = Split(entry.Trim());
            if (!Uri.TryCreate(address, UriKind.Absolute, out Uri? uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            {
                throw new InvalidDataException($"'{entry}' is not an http(s) upstream address");
            }
            return new UpstreamDescriptor(name.Length == 0 ? uri.Authority : name, uri);
        }

        // The separator is the first '=', so the address may contain '=' in its query.
        private static (string Name, string Address) Split(string entry)
        {
            int separator = entry.IndexOf('=');
            if (separator < 0)
            {
                return (string.Empty, entry);
            }
            return (entry[..separator].Trim(), entry[(separator + 1)..].Trim());
        }
    }
}
