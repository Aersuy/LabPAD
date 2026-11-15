namespace ReverseProxy.Caching
{
    // The cache backend could not be reached or did not answer in time. The cache is an
    // optimization, so the caller answers the request from a node instead; it is never
    // a failure of the request itself.
    public sealed class CacheBackendException : Exception
    {
        public CacheBackendException(string message, Exception innerException)
            : base(message, innerException)
        {
        }
    }
}
