using http_contracts.Client;
using http_contracts.Contracts;
using System.Net.Http.Json;
using WarehouseMcp.Configuration;

namespace WarehouseMcp.Gateway
{
    // What the MCP tools need from the running system. A port, so the tools can be
    // tested on a fake and the server on in-process warehouse nodes.
    public interface IWarehouseGateway
    {
        Task<HealthResource> GetProxyHealthAsync(CancellationToken ct);
        Task<HealthResource> GetWarehouseHealthAsync(CancellationToken ct);
        Task<ProxyMetricsResource> GetMetricsAsync(CancellationToken ct);
        Task<CacheSettingsResource> SetCacheAsync(bool enabled, CancellationToken ct);

        Task<MessagePageResource> GetMessagesAsync(string? subject, int offset, int limit, CancellationToken ct);
        Task<MessageResource?> GetMessageAsync(Guid messageId, CancellationToken ct);
        Task<DeliveryStatusListResource> GetDeliveriesAsync(Guid messageId, CancellationToken ct);
        Task<StoreResultResource> PutMessageAsync(MessageResource message, CancellationToken ct);

        IReadOnlyList<NodeEndpoint> Nodes { get; }
        Task<HealthResource> GetNodeHealthAsync(NodeEndpoint node, CancellationToken ct);
        Task<FaultStateResource> GetNodeFaultAsync(NodeEndpoint node, CancellationToken ct);
        Task<FaultStateResource> SetNodeFaultAsync(NodeEndpoint node, FaultRequest fault, CancellationToken ct);
    }

    // The real gateway: the warehouse API through the proxy (the same typed client the
    // senders and receivers use), plus the proxy's own endpoints and the per-node switch.
    public sealed class WarehouseGateway : IWarehouseGateway
    {
        private readonly HttpClient _proxy;
        private readonly WarehouseClient _warehouse;
        private readonly HttpClient _nodes;

        public WarehouseGateway(HttpClient proxy, HttpClient nodes, IReadOnlyList<NodeEndpoint> nodeEndpoints)
        {
            ArgumentNullException.ThrowIfNull(proxy);
            ArgumentNullException.ThrowIfNull(nodes);
            _proxy = proxy;
            _nodes = nodes;
            _warehouse = new WarehouseClient(proxy, WarehouseFormat.Json);
            Nodes = nodeEndpoints;
        }

        public IReadOnlyList<NodeEndpoint> Nodes { get; }

        public Task<HealthResource> GetProxyHealthAsync(CancellationToken ct) =>
            GetAsync<HealthResource>(_proxy, "/proxy/health", ct);

        // Forwarded by the proxy to whichever node it picks: "can the system serve a request".
        public Task<HealthResource> GetWarehouseHealthAsync(CancellationToken ct) =>
            GetAsync<HealthResource>(_proxy, "/health", ct);

        public Task<ProxyMetricsResource> GetMetricsAsync(CancellationToken ct) =>
            GetAsync<ProxyMetricsResource>(_proxy, "/metrics", ct);

        public async Task<CacheSettingsResource> SetCacheAsync(bool enabled, CancellationToken ct)
        {
            using HttpResponseMessage reply = await _proxy.PutAsJsonAsync(
                "/proxy/admin/cache", new CacheSettingsResource { Enabled = enabled }, ct);
            return await ReadAsync<CacheSettingsResource>(reply, ct);
        }

        public Task<MessagePageResource> GetMessagesAsync(string? subject, int offset, int limit, CancellationToken ct) =>
            _warehouse.GetMessagesAsync(subject, offset, limit, ct);

        public Task<MessageResource?> GetMessageAsync(Guid messageId, CancellationToken ct) =>
            _warehouse.GetMessageAsync(messageId, ct);

        public Task<DeliveryStatusListResource> GetDeliveriesAsync(Guid messageId, CancellationToken ct) =>
            _warehouse.GetDeliveryStatusesAsync(messageId, ct);

        public Task<StoreResultResource> PutMessageAsync(MessageResource message, CancellationToken ct) =>
            _warehouse.PutMessageAsync(message, ct);

        public Task<HealthResource> GetNodeHealthAsync(NodeEndpoint node, CancellationToken ct) =>
            GetAsync<HealthResource>(_nodes, new Uri(node.BaseUri, "/health").ToString(), ct);

        // The control plane, which fault injection never touches: the only reliable way to
        // read a node's fault while that fault is failing its other endpoints, /health included.
        public Task<FaultStateResource> GetNodeFaultAsync(NodeEndpoint node, CancellationToken ct) =>
            GetAsync<FaultStateResource>(_nodes, new Uri(node.BaseUri, "/admin/fault").ToString(), ct);

        public async Task<FaultStateResource> SetNodeFaultAsync(NodeEndpoint node, FaultRequest fault, CancellationToken ct)
        {
            using HttpResponseMessage reply = await _nodes.PostAsJsonAsync(new Uri(node.BaseUri, "/admin/fault"), fault, ct);
            return await ReadAsync<FaultStateResource>(reply, ct);
        }

        private static async Task<T> GetAsync<T>(HttpClient client, string uri, CancellationToken ct)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.Accept.ParseAdd("application/json");
            using HttpResponseMessage reply = await client.SendAsync(request, ct);
            return await ReadAsync<T>(reply, ct);
        }

        private static async Task<T> ReadAsync<T>(HttpResponseMessage reply, CancellationToken ct)
        {
            byte[] payload = await reply.Content.ReadAsByteArrayAsync(ct);
            if (!reply.IsSuccessStatusCode)
            {
                throw new WarehouseRequestException((int)reply.StatusCode, System.Text.Encoding.UTF8.GetString(payload));
            }
            return ResourceSerializer.Deserialize<T>(payload, WarehouseFormat.Json);
        }
    }
}
