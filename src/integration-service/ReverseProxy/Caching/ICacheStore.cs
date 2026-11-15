namespace ReverseProxy.Caching
{
    // What a cached reply looks like in the store: the bytes, or none on a miss, plus
    // the invalidation generation they were read under.
    public readonly record struct StoredReply(byte[]? Payload, long Generation);

    // Where the cached replies live. The store owns the atomicity of the invalidation
    // generation and of the hold off: a reply may only be stored if no write happened
    // since the generation the reader observed.
    //
    // No method takes a CancellationToken: the deadline of a backend call is the
    // backend's own operation timeout, not the deadline of the client request.
    // Every method throws CacheBackendException when the backend is unreachable.
    public interface ICacheStore
    {
        Task<StoredReply> GetAsync(string entryId);

        // False when the reply was not stored: a write invalidated after
        // observedGeneration was read, or the store is holding off after an
        // uncertain write.
        Task<bool> StoreAsync(string entryId, byte[] payload, TimeSpan timeToLive, long observedGeneration);

        // Moves the generation and drops what the previous one held, returning how many
        // entries were dropped. holdOff > 0 also refuses to store anything for that long.
        Task<int> InvalidateAsync(TimeSpan holdOff);

        // Entries of the current generation that have not expired.
        Task<long> CountAsync();
    }
}
