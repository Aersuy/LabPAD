using http_contracts.Client;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using ReverseProxy.Caching;
using ReverseProxy.Configuration;
using ReverseProxy.Metrics;
using ReverseProxy.Pipeline;
using ReverseProxy.Routing;
using shared.Logging;

namespace UnitTests.Http
{
    // Starts the real reverse proxy in process over TestServer, with the same
    // composition as ReverseProxy/Program.cs. The HttpClient it uses towards the
    // upstreams is replaced, so the warehouse nodes can be in-process too.
    public sealed class ProxyServerFixture : IAsyncDisposable
    {
        private readonly IHost _host;
        private readonly string _logPath;

        private ProxyServerFixture(IHost host, string logPath)
        {
            _host = host;
            _logPath = logPath;
            Client = host.GetTestClient();
            Metrics = host.Services.GetRequiredService<ProxyMetrics>();
            Reporter = host.Services.GetRequiredService<MetricsReporter>();
            Pool = host.Services.GetRequiredService<UpstreamPool>();
        }

        public HttpClient Client { get; }
        public ProxyMetrics Metrics { get; }
        public MetricsReporter Reporter { get; }
        public UpstreamPool Pool { get; }

        public WarehouseClient TypedClient(WarehouseFormat format = WarehouseFormat.Json) => new(Client, format);

        public Upstream Upstream(string name) => Pool.All.Single(upstream => upstream.Name == name);

        public static async Task<ProxyServerFixture> StartAsync(
            ProxySettings settings, HttpMessageHandler upstreams, TimeProvider clock)
        {
            string logPath = Path.Combine(Path.GetTempPath(), $"proxy-server-test-{Guid.NewGuid():N}.log");
            var logger = new FileLogger(logPath);

            IHost host = await new HostBuilder()
                .ConfigureWebHost(web =>
                {
                    web.UseTestServer();
                    web.ConfigureServices(services => Register(services, settings, logger, clock, upstreams));
                    web.Configure(app => Configure(app));
                })
                .StartAsync();
            return new ProxyServerFixture(host, logPath);
        }

        private static void Register(
            IServiceCollection services,
            ProxySettings settings,
            FileLogger logger,
            TimeProvider clock,
            HttpMessageHandler upstreams)
        {
            services.AddRouting();
            services.AddReverseProxy(settings, logger, clock, () => 0);
            // Registered last so they win over the ones the proxy builds itself: the
            // pooled client towards the upstreams, and the cache backend, which in the
            // running proxy is Redis and here is an in-process store on the test clock.
            services.AddSingleton(new HttpClient(upstreams) { Timeout = Timeout.InfiniteTimeSpan });
            services.AddSingleton<ICacheStore>(new FakeCacheStore(clock));
        }

        private static void Configure(IApplicationBuilder app)
        {
            app.UseRouting();
            app.UseEndpoints(endpoints =>
            {
                endpoints.MapControllers();
                ProxyEndpoint endpoint = app.ApplicationServices.GetRequiredService<ProxyEndpoint>();
                endpoints.Map("/{**path}", endpoint.HandleAsync);
            });
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await _host.StopAsync();
            _host.Dispose();
            Pool.Dispose();
            try { File.Delete(_logPath); }
            catch (IOException) { }
        }
    }
}
