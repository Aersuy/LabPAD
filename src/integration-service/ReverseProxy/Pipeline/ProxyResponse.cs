namespace ReverseProxy.Pipeline
{
    // One upstream reply, buffered so it can be cached and replayed.
    public sealed class ProxyResponse
    {
        public required int StatusCode { get; init; }
        public required string? ContentType { get; init; }
        public required byte[] Body { get; init; }

        // Name of the node that answered, empty when the proxy answered by itself
        // (cache hit, or every upstream refused).
        public required string UpstreamName { get; init; }

        public bool FromCache { get; init; }

        // Only a plain 200 is worth storing: 201 and 404 describe a moment, not a state
        // the next client can reuse.
        public bool IsCacheable => StatusCode == 200;

        public bool IsUpstreamFailure => StatusCode >= 500;

        public ProxyResponse AsCacheHit() => new()
        {
            StatusCode = StatusCode,
            ContentType = ContentType,
            Body = Body,
            UpstreamName = UpstreamName,
            FromCache = true,
        };
    }
}
