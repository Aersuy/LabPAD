using http_contracts.Contracts;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using System.ComponentModel;
using WarehouseMcp.Configuration;
using WarehouseMcp.Gateway;
using WarehouseMcp.Logs;

namespace WarehouseMcp.Tools
{
    public sealed record DeploymentInfo(
        string Version, string Environment, string Region, string WarehouseUrl,
        IReadOnlyList<string> Nodes, bool OperationsEnabled, bool CloudLogs, DateTime StartedAtUtc);

    // Observation tools: read only, safe to call at any time. Together they answer
    // "is the system healthy, and if not, where is the problem".
    [McpServerToolType]
    public sealed class SystemTools
    {
        private static readonly DateTime StartedAt = DateTime.UtcNow;

        private readonly IWarehouseGateway _gateway;
        private readonly McpSettings _settings;
        private readonly ILogReader _logs;

        public SystemTools(IWarehouseGateway gateway, McpSettings settings, ILogReader logs)
        {
            _gateway = gateway;
            _settings = settings;
            _logs = logs;
        }

        [McpServerTool(Name = "get_system_health", ReadOnly = true, Idempotent = true)]
        [Description("Health of the LabPAD message system deployed on Google Cloud: reverse proxy, warehouse nodes " +
                     "(circuit breaker state, failure rate, p95 latency), the shared cache (Memorystore Redis) and " +
                     "end-to-end latency. Returns a verdict (healthy/degraded/down) and a list of concrete findings. " +
                     "Start here for any question about whether the system works.")]
        public async Task<HealthReport> GetSystemHealthAsync(CancellationToken ct)
        {
            bool proxyUp = await Try(() => _gateway.GetProxyHealthAsync(ct)) is not null;
            HealthResource? warehouse = await Try(() => _gateway.GetWarehouseHealthAsync(ct));
            string? metricsError = null;
            ProxyMetricsResource? metrics = null;
            try
            {
                metrics = await _gateway.GetMetricsAsync(ct);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or http_contracts.Client.WarehouseRequestException)
            {
                metricsError = ex.Message;
            }
            return SystemDiagnosis.Evaluate(proxyUp, warehouse, metrics, metricsError);
        }

        [McpServerTool(Name = "get_proxy_metrics", ReadOnly = true, Idempotent = true)]
        [Description("Raw metrics of the reverse proxy since it started: request counts, cache hits/misses/invalidations, " +
                     "retries, breaker short circuits, bulkhead rejections, latency percentiles (p50/p95/p99) end to end " +
                     "and per warehouse node.")]
        public Task<ProxyMetricsResource> GetProxyMetricsAsync(CancellationToken ct) =>
            ToolErrors.Guard(() => _gateway.GetMetricsAsync(ct));

        [McpServerTool(Name = "get_deployment_info", ReadOnly = true, Idempotent = true)]
        [Description("Which version (git commit) of the system is deployed, in which environment and Google Cloud region, " +
                     "and which warehouse nodes the MCP server knows about.")]
        public DeploymentInfo GetDeploymentInfo() => new(
            _settings.Version,
            _settings.Environment,
            string.IsNullOrEmpty(_settings.Region) ? "local" : _settings.Region,
            _settings.WarehouseUrl.ToString(),
            _settings.Nodes.Select(n => n.Name).ToList(),
            _settings.OperationsEnabled,
            _logs.Configured,
            StartedAt);

        [McpServerTool(Name = "get_recent_logs", ReadOnly = true, Idempotent = true)]
        [Description("Recent log lines of one service from Google Cloud Logging. Services: proxy, mcp, dw-1, dw-2, dw-3, " +
                     "nginx. Use it to explain a finding of get_system_health (why a node fails, what the proxy retried).")]
        public async Task<object> GetRecentLogsAsync(
            [Description("Service name: proxy, mcp, nginx, dw-1, dw-2 or dw-3")] string service,
            [Description("How many minutes back to read (1-180)")] int minutes = 15,
            [Description("Only lines containing this text, e.g. Error or a message id")] string? contains = null,
            [Description("Maximum number of lines, newest kept (1-200)")] int limit = 50,
            CancellationToken ct = default)
        {
            if (!_logs.Configured)
            {
                return new { configured = false, note = "No Cloud Logging project configured (local run): use docker logs." };
            }
            string name = (service ?? string.Empty).Trim().ToLowerInvariant();
            if (name.Length == 0 || name.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-'))
            {
                throw new McpException("service must be a plain service name such as dw-1 or proxy");
            }
            IReadOnlyList<LogLine> lines = await _logs.ReadRecentAsync(
                name, TimeSpan.FromMinutes(Math.Clamp(minutes, 1, 180)), contains, Math.Clamp(limit, 1, 200), ct);
            return new { configured = true, service = name, count = lines.Count, lines };
        }

        private static async Task<T?> Try<T>(Func<Task<T>> call) where T : class
        {
            try
            {
                return await call();
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or http_contracts.Client.WarehouseRequestException)
            {
                return null;
            }
        }
    }
}
