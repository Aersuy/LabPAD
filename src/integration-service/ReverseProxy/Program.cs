using http_contracts.Configuration;
using Microsoft.AspNetCore.Connections;
using ReverseProxy.Configuration;
using ReverseProxy.Metrics;
using ReverseProxy.Pipeline;
using shared.Logging;

// Reverse proxy of part 3. Clients only ever talk to this node: it forwards every
// request to one of the warehouse nodes, caches the safe reads and protects the
// system when a warehouse becomes slow or unavailable.
ProxySettings settings = ProxySettings.FromEnvironment(EnvironmentReader.FromProcess());
var logger = new FileLogger(settings.LogPath);

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.ConfigureKestrel(kestrel =>
{
    kestrel.Listen(settings.BindIp, settings.BindPort, listen => listen.Use(next =>
    {
        // Counts client connections so /metrics shows that they are kept and reused.
        ProxyMetrics metrics = listen.ApplicationServices.GetRequiredService<ProxyMetrics>();
        return async connection =>
        {
            metrics.ClientConnectionOpened();
            try
            {
                await next(connection);
            }
            finally
            {
                metrics.ClientConnectionClosed();
            }
        };
    }));
    kestrel.Limits.MaxRequestBodySize = settings.MaxBodyBytes;
    // Smart proxy, client side: connections are persistent (HTTP/1.1 keep-alive), an
    // idle one is kept for ClientKeepAlive, so a client reuses it for its next request.
    kestrel.Limits.KeepAliveTimeout = settings.ClientKeepAlive;
    if (settings.MaxClientConnections > 0)
    {
        kestrel.Limits.MaxConcurrentConnections = settings.MaxClientConnections;
    }
});
builder.Logging.SetMinimumLevel(LogLevel.Warning);
builder.Services.AddReverseProxy(settings, logger, TimeProvider.System, () => Random.Shared.NextDouble());

var app = builder.Build();
app.MapControllers();

// Everything that is not owned by the proxy is forwarded unchanged, which is what
// makes the distribution transparent to the client.
ProxyEndpoint endpoint = app.Services.GetRequiredService<ProxyEndpoint>();
app.Map("/{**path}", endpoint.HandleAsync);

logger.Log("Proxy", "Info",
    $"Proxy listening on {settings.BindIp}:{settings.BindPort}, upstreams: {string.Join(", ", settings.Upstreams.Select(u => u.Name))}");
await app.RunAsync();
