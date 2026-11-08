namespace http_contracts.Client
{
    // Where a client sends its requests and in which representation. Validated once,
    // from values the application boundary collected from the environment or the user.
    public sealed record ClientEndpointSettings(Uri BaseAddress, WarehouseFormat Format, TimeSpan RequestTimeout)
    {
        public static ClientEndpointSettings Create(string? baseAddress, string? format, int timeoutMilliseconds)
        {
            if (timeoutMilliseconds < 1)
            {
                throw new InvalidDataException("The request timeout must be at least one millisecond");
            }
            return new ClientEndpointSettings(
                ParseBaseAddress(baseAddress),
                ParseFormat(format),
                TimeSpan.FromMilliseconds(timeoutMilliseconds));
        }

        public static WarehouseFormat ParseFormat(string? format)
        {
            string value = (format ?? string.Empty).Trim();
            if (value.Length == 0)
            {
                return WarehouseFormat.Json;
            }
            if (!Enum.TryParse(value, ignoreCase: true, out WarehouseFormat parsed))
            {
                throw new InvalidDataException($"'{format}' is not a known format, use json or xml");
            }
            return parsed;
        }

        private static Uri ParseBaseAddress(string? baseAddress)
        {
            if (!Uri.TryCreate((baseAddress ?? string.Empty).Trim(), UriKind.Absolute, out Uri? uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            {
                throw new InvalidDataException($"'{baseAddress}' is not an http(s) address");
            }
            return uri;
        }
    }
}
