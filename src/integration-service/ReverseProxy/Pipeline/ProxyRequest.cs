namespace ReverseProxy.Pipeline
{
    // One client request, decoupled from ASP.NET so the pipeline stages can be
    // written and tested as plain classes. Immutable: the same instance is replayed
    // on a retry against another upstream.
    public sealed class ProxyRequest
    {
        public required string Method { get; init; }

        // Absolute path, starting with '/'.
        public required string Path { get; init; }

        // Query string without the leading '?', empty when there is none.
        public required string Query { get; init; }

        public required string Accept { get; init; }
        public required string? ContentType { get; init; }
        public required byte[] Body { get; init; }

        public bool IsRead => HasMethod("GET") || HasMethod("HEAD");

        public bool IsWrite => !IsRead;

        public string PathAndQuery => Query.Length == 0 ? Path : $"{Path}?{Query}";

        private bool HasMethod(string method) => string.Equals(Method, method, StringComparison.OrdinalIgnoreCase);
    }
}
