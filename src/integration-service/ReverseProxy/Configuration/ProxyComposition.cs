using Microsoft.Extensions.DependencyInjection;
using ReverseProxy.Caching;
using ReverseProxy.Controllers;
using ReverseProxy.Metrics;
using ReverseProxy.Pipeline;
using ReverseProxy.Resilience;
using ReverseProxy.Routing;
using shared.Logging;
using StackExchange.Redis;
using System.Net;

namespace ReverseProxy.Configuration
{
    // Wiring of the proxy, in one place, so the running proxy and the tests compose
    // the same pipeline: caching wraps retrying, retrying wraps the guarded call.
    public static class ProxyComposition
    {
        public static IServiceCollection AddReverseProxy(
            this IServiceCollection services,
            ProxySettings settings,
            FileLogger logger,
            TimeProvider clock,
            Func<double> jitterSampler)
        {
            ArgumentNullException.ThrowIfNull(services);
            ArgumentNullException.ThrowIfNull(settings);
            services.AddSingleton(settings);
            services.AddSingleton(logger);
            services.AddSingleton(clock);
            services.AddSingleton(new ProxyMetrics(settings.LatencyWindowSize));
            services.AddSingleton<IConnectionMultiplexer>(_ => ConnectToCache(settings));
            services.AddSingleton<ICacheStore>(provider => new RedisCacheStore(
                provider.GetRequiredService<IConnectionMultiplexer>(), settings.RedisKeyPrefix));
            services.AddSingleton(provider => new ResponseCache(
                provider.GetRequiredService<ICacheStore>(), settings.CacheTimeToLive, settings.CacheEnabled));
            services.AddSingleton(BuildPool(settings, clock));
            services.AddSingleton(CreateUpstreamClient(settings));
            services.AddSingleton<MetricsReporter>();
            services.AddSingleton<UpstreamCaller>();
            services.AddSingleton<ProxyEndpoint>();
            services.AddSingleton<IRequestForwarder>(provider => BuildPipeline(provider, settings, jitterSampler));
            return AddProxyControllers(services);
        }

        // AbortOnConnectFail false is what makes the shared cache optional at runtime:
        // the proxy starts even when Redis is down, every read is answered by a node in
        // the meantime, and the client reconnects on its own once Redis is back.
        //
        // FailFast is what makes that cheap. The default backlog policy queues a command
        // while there is no connection and only fails it when the timeout heartbeat
        // notices, so every read would wait out AsyncTimeout (measured: reads at ~1s and
        // throughput down tenfold with Redis stopped). FailFast refuses at once, so a
        // cache that is down costs a counter and nothing else.
        private static IConnectionMultiplexer ConnectToCache(ProxySettings settings)
        {
            ConfigurationOptions options = ConfigurationOptions.Parse(settings.RedisConnection);
            options.AbortOnConnectFail = false;
            options.BacklogPolicy = BacklogPolicy.FailFast;
            options.ClientName = "reverse-proxy";
            options.AsyncTimeout = (int)settings.RedisOperationTimeout.TotalMilliseconds;
            options.SyncTimeout = options.AsyncTimeout;
            options.ConnectTimeout = (int)settings.RedisOperationTimeout.TotalMilliseconds;
            return ConnectionMultiplexer.Connect(options);
        }

        private static UpstreamPool BuildPool(ProxySettings settings, TimeProvider clock) =>
            new(settings.Upstreams.Select(descriptor => new Upstream(
                descriptor.Name,
                descriptor.BaseUri,
                new CircuitBreaker(settings.BreakerFailureThreshold, settings.BreakerOpenDuration, clock),
                new ConcurrencyGate(settings.BulkheadCapacity),
                settings.LatencyWindowSize)));

        private static IRequestForwarder BuildPipeline(
            IServiceProvider provider, ProxySettings settings, Func<double> jitterSampler)
        {
            var metrics = provider.GetRequiredService<ProxyMetrics>();
            var logger = provider.GetRequiredService<FileLogger>();
            var retrying = new RetryingForwarder(
                provider.GetRequiredService<UpstreamPool>(),
                provider.GetRequiredService<UpstreamCaller>(),
                new BackoffCalculator(settings.BackoffBase, settings.BackoffMax, settings.JitterFraction),
                settings,
                metrics,
                jitterSampler,
                logger);
            return new CachingForwarder(retrying, provider.GetRequiredService<ResponseCache>(), metrics, logger);
        }

        // Smart proxy: one pooled client for every upstream, so the TCP connections to
        // the warehouse nodes are kept alive and reused instead of being reopened per
        // request. The per attempt deadline is enforced with a token, not with
        // HttpClient.Timeout, so the two timeouts cannot disagree.
        private static HttpClient CreateUpstreamClient(ProxySettings settings) =>
            new(new SocketsHttpHandler
            {
                PooledConnectionLifetime = TimeSpan.FromMinutes(5),
                PooledConnectionIdleTimeout = TimeSpan.FromMinutes(2),
                MaxConnectionsPerServer = settings.BulkheadCapacity,
                ConnectTimeout = settings.UpstreamTimeout,
                AutomaticDecompression = DecompressionMethods.None,
                AllowAutoRedirect = false,
            })
            {
                Timeout = Timeout.InfiniteTimeSpan,
            };

        private static IServiceCollection AddProxyControllers(IServiceCollection services)
        {
            services.AddControllers(options =>
                {
                    options.RespectBrowserAcceptHeader = true;
                    options.FormatterMappings.SetMediaTypeMappingForFormat("json", "application/json");
                    options.FormatterMappings.SetMediaTypeMappingForFormat("xml", "application/xml");
                })
                .AddXmlSerializerFormatters()
                .AddApplicationPart(typeof(MetricsController).Assembly);
            return services;
        }
    }
}
