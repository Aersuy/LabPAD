namespace http_contracts.Client
{
    // Builds the HttpClient the typed client sits on. Connections are pooled and kept
    // alive, so a client that keeps publishing or polling reuses one connection to the
    // proxy instead of opening one per request.
    public static class WarehouseClientFactory
    {
        public static HttpClient CreateHttpClient(ClientEndpointSettings settings)
        {
            ArgumentNullException.ThrowIfNull(settings);
            return new HttpClient(new SocketsHttpHandler
            {
                PooledConnectionLifetime = TimeSpan.FromMinutes(5),
                PooledConnectionIdleTimeout = TimeSpan.FromMinutes(2),
                ConnectTimeout = settings.RequestTimeout,
            })
            {
                BaseAddress = settings.BaseAddress,
                Timeout = settings.RequestTimeout,
            };
        }
    }
}
