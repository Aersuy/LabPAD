using http_contracts.Configuration;
using ReverseProxy.Caching;
using ReverseProxy.Configuration;
using ReverseProxy.Metrics;
using ReverseProxy.Pipeline;
using ReverseProxy.Resilience;
using ReverseProxy.Routing;
using shared.Logging;

namespace UnitTests.Http
{
    // Builds the real proxy pipeline over stubbed upstreams, with the same composition
    // the running proxy uses. The policies are tightened so the tests stay fast.
    public sealed class ProxyPipelineBuilder
    {
        private readonly List<string> _upstreamNames = ["dw-1", "dw-2"];
        private readonly Dictionary<string, string> _settings = new(StringComparer.OrdinalIgnoreCase);

        public ProxyPipelineBuilder()
        {
            _settings["PROXY_UPSTREAM_TIMEOUT_MS"] = "300";
            _settings["PROXY_BACKOFF_BASE_MS"] = "1";
            _settings["PROXY_BACKOFF_MAX_MS"] = "2";
            _settings["PROXY_JITTER_FRACTION"] = "0";
            _settings["PROXY_CACHE_TTL_MS"] = "5000";
            _settings["PROXY_BULKHEAD_WAIT_MS"] = "0";
        }

        public ProxyPipelineBuilder WithUpstreams(params string[] names)
        {
            _upstreamNames.Clear();
            _upstreamNames.AddRange(names);
            return this;
        }

        public ProxyPipelineBuilder With(string variable, string value)
        {
            _settings[variable] = value;
            return this;
        }

        public static UpstreamPool BuildPool(IReadOnlyList<string> names)
        {
            ProxySettings settings = new ProxyPipelineBuilder().WithUpstreams([.. names]).BuildSettings();
            return BuildPool(settings, ManualTimeProvider.AtEpoch());
        }

        public ProxyHarness Build()
        {
            ProxySettings settings = BuildSettings();
            ManualTimeProvider clock = ManualTimeProvider.AtEpoch();
            var handler = new StubUpstreamHandler();
            var metrics = new ProxyMetrics(settings.LatencyWindowSize);
            var store = new FakeCacheStore(clock);
            var cache = new ResponseCache(store, settings.CacheTimeToLive, settings.CacheEnabled);
            UpstreamPool pool = BuildPool(settings, clock);
            string logPath = Path.Combine(Path.GetTempPath(), $"proxy-test-{Guid.NewGuid():N}.log");
            var logger = new FileLogger(logPath);

            IRequestForwarder pipeline = BuildPipeline(settings, handler, metrics, cache, pool, clock, logger);
            return new ProxyHarness(handler, metrics, store, cache, pool, clock, pipeline, logPath);
        }

        public ProxySettings BuildSettings()
        {
            var values = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
            {
                ["PROXY_UPSTREAMS"] = string.Join(',', _upstreamNames.Select(name => $"{name}=http://{name}:7001")),
            };
            foreach (KeyValuePair<string, string> setting in _settings)
            {
                values[setting.Key] = setting.Value;
            }
            return ProxySettings.FromEnvironment(new EnvironmentReader(values));
        }

        private static UpstreamPool BuildPool(ProxySettings settings, TimeProvider clock) =>
            new(settings.Upstreams.Select(descriptor => new Upstream(
                descriptor.Name,
                descriptor.BaseUri,
                new CircuitBreaker(settings.BreakerFailureThreshold, settings.BreakerOpenDuration, clock),
                new ConcurrencyGate(settings.BulkheadCapacity),
                settings.LatencyWindowSize)));

        private static IRequestForwarder BuildPipeline(
            ProxySettings settings,
            StubUpstreamHandler handler,
            ProxyMetrics metrics,
            ResponseCache cache,
            UpstreamPool pool,
            TimeProvider clock,
            FileLogger logger)
        {
            var http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
            var caller = new UpstreamCaller(http, settings, metrics, clock, logger);
            var retrying = new RetryingForwarder(
                pool,
                caller,
                new BackoffCalculator(settings.BackoffBase, settings.BackoffMax, settings.JitterFraction),
                settings,
                metrics,
                () => 0,
                logger);
            return new CachingForwarder(retrying, cache, metrics, logger);
        }
    }

    // Everything a pipeline test needs to drive the proxy and inspect what it did.
    public sealed class ProxyHarness : IDisposable
    {
        private readonly string _logPath;

        public ProxyHarness(
            StubUpstreamHandler handler,
            ProxyMetrics metrics,
            FakeCacheStore store,
            ResponseCache cache,
            UpstreamPool pool,
            ManualTimeProvider clock,
            IRequestForwarder pipeline,
            string logPath)
        {
            Handler = handler;
            Metrics = metrics;
            Store = store;
            Cache = cache;
            Pool = pool;
            Clock = clock;
            Pipeline = pipeline;
            Reporter = new MetricsReporter(metrics, pool, cache);
            _logPath = logPath;
        }

        public StubUpstreamHandler Handler { get; }
        public ProxyMetrics Metrics { get; }

        // The cache backend, so a test can take it down.
        public FakeCacheStore Store { get; }

        public ResponseCache Cache { get; }
        public UpstreamPool Pool { get; }
        public ManualTimeProvider Clock { get; }
        public IRequestForwarder Pipeline { get; }
        public MetricsReporter Reporter { get; }

        public Task<ProxyResponse> GetAsync(string path, string query = "", string accept = "application/json") =>
            Pipeline.ForwardAsync(
                new ProxyRequest
                {
                    Method = "GET",
                    Path = path,
                    Query = query,
                    Accept = accept,
                    ContentType = null,
                    Body = [],
                },
                CancellationToken.None);

        public Task<ProxyResponse> PutAsync(string path, string body = "{}") =>
            Pipeline.ForwardAsync(
                new ProxyRequest
                {
                    Method = "PUT",
                    Path = path,
                    Query = string.Empty,
                    Accept = "application/json",
                    ContentType = "application/json",
                    Body = System.Text.Encoding.UTF8.GetBytes(body),
                },
                CancellationToken.None);

        public Upstream Upstream(string name) => Pool.All.Single(upstream => upstream.Name == name);

        public void Dispose()
        {
            Pool.Dispose();
            try { File.Delete(_logPath); }
            catch (IOException) { }
        }
    }
}
