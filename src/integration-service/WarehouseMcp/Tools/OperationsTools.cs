using http_contracts.Contracts;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using shared.Logging;
using System.ComponentModel;
using WarehouseMcp.Configuration;
using WarehouseMcp.Gateway;

namespace WarehouseMcp.Tools
{
    // Status: ok, faulted (it answers, but its own injected fault failed the health check)
    // or unreachable (not even the control plane answers).
    public sealed record NodeState(
        string Node, string Status, bool FaultActive, int LatencyMs, double FailurePercent, string? Error);

    // Tools that change the running system, for resilience experiments: make a node slow
    // or failing and watch how the proxy (retry, breaker, cache) absorbs it. Registered
    // only when MCP_OPERATIONS_ENABLED is true, and every call is logged.
    [McpServerToolType]
    public sealed class OperationsTools
    {
        private readonly IWarehouseGateway _gateway;
        private readonly FileLogger _logger;

        public OperationsTools(IWarehouseGateway gateway, FileLogger logger)
        {
            _gateway = gateway;
            _logger = logger;
        }

        [McpServerTool(Name = "list_nodes", ReadOnly = true, Idempotent = true)]
        [Description("Each warehouse node asked directly (not through the proxy): is it up, and which fault " +
                     "injection (latency, failure percentage) is active on it.")]
        public async Task<IReadOnlyList<NodeState>> ListNodesAsync(CancellationToken ct = default)
        {
            var states = new List<NodeState>();
            foreach (NodeEndpoint node in _gateway.Nodes)
            {
                states.Add(await DescribeAsync(node, ct));
            }
            return states;
        }

        // The fault comes from the control plane first: a node failing 100% of its requests
        // also fails /health, and must show up as "faulted", not as down without a fault.
        private async Task<NodeState> DescribeAsync(NodeEndpoint node, CancellationToken ct)
        {
            FaultStateResource fault;
            try
            {
                fault = await _gateway.GetNodeFaultAsync(node, ct);
            }
            catch (Exception ex) when (IsUnreachable(ex))
            {
                return new NodeState(node.Name, "unreachable", false, 0, 0, ex.Message);
            }
            bool active = fault.LatencyMs > 0 || fault.FailurePercent > 0;
            try
            {
                HealthResource health = await _gateway.GetNodeHealthAsync(node, ct);
                return new NodeState(node.Name, health.Status, active, fault.LatencyMs, fault.FailurePercent, null);
            }
            catch (Exception ex) when (IsUnreachable(ex))
            {
                return new NodeState(node.Name, active ? "faulted" : "unreachable", active,
                    fault.LatencyMs, fault.FailurePercent, ex.Message);
            }
        }

        private static bool IsUnreachable(Exception ex) =>
            ex is HttpRequestException or TaskCanceledException or http_contracts.Client.WarehouseRequestException;

        [McpServerTool(Name = "set_node_fault", Destructive = true, Idempotent = true)]
        [Description("Fault injection on one warehouse node: add latency to every request and/or fail a percentage " +
                     "of them with 503. Use latencyMs=0 and failurePercent=0 to clear it. For demonstrating the " +
                     "proxy's retry, circuit breaker and cache.")]
        public async Task<FaultStateResource> SetNodeFaultAsync(
            [Description("Node name, e.g. dw-2 (see list_nodes)")] string node,
            [Description("Added latency in milliseconds, 0-10000")] int latencyMs = 0,
            [Description("Percentage of requests answered with 503, 0-100")] double failurePercent = 0,
            CancellationToken ct = default)
        {
            NodeEndpoint target = Find(node);
            var fault = new FaultRequest
            {
                LatencyMs = Math.Clamp(latencyMs, 0, 10_000),
                FailurePercent = Math.Clamp(failurePercent, 0, 100),
            };
            _logger.Log("Mcp", "Warning", $"set_node_fault {target.Name}: {fault.LatencyMs}ms, {fault.FailurePercent}%");
            return await ToolErrors.Guard(() => _gateway.SetNodeFaultAsync(target, fault, ct));
        }

        [McpServerTool(Name = "set_proxy_cache", Destructive = true, Idempotent = true)]
        [Description("Turns the reverse proxy's shared response cache (Memorystore Redis) on or off, to compare latency with and without it.")]
        public async Task<CacheSettingsResource> SetProxyCacheAsync(
            [Description("true to enable the cache, false to disable it")] bool enabled, CancellationToken ct = default)
        {
            _logger.Log("Mcp", "Warning", $"set_proxy_cache {enabled}");
            return await ToolErrors.Guard(() => _gateway.SetCacheAsync(enabled, ct));
        }

        private NodeEndpoint Find(string node) =>
            _gateway.Nodes.FirstOrDefault(n => string.Equals(n.Name, node?.Trim(), StringComparison.OrdinalIgnoreCase))
            ?? throw new McpException(
                $"Unknown node '{node}'. Known nodes: {string.Join(", ", _gateway.Nodes.Select(n => n.Name))}");
    }
}
