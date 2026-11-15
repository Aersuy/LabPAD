using http_contracts.Contracts;
using System.Net.Http.Json;
using System.Text.Json;

namespace LoadTest
{
    // The control plane calls of an evidence run: the fault profile of one warehouse
    // node, the proxy cache switch and the proxy metrics.
    public sealed class StackControl
    {
        private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

        private readonly HttpClient _proxy;
        private readonly HttpClient _faultNode;

        public StackControl(HttpClient proxy, HttpClient faultNode)
        {
            _proxy = proxy;
            _faultNode = faultNode;
        }

        public async Task SetNodeConditionAsync(NodeCondition condition, int slowLatencyMs, CancellationToken ct)
        {
            FaultRequest fault = condition switch
            {
                NodeCondition.Healthy => new FaultRequest(),
                NodeCondition.Slow => new FaultRequest { LatencyMs = slowLatencyMs },
                NodeCondition.Unavailable => new FaultRequest { FailurePercent = 100 },
                _ => throw new ArgumentOutOfRangeException(nameof(condition), condition, "Unknown condition"),
            };
            using HttpResponseMessage reply = await _faultNode.PostAsJsonAsync("/admin/fault", fault, ct);
            reply.EnsureSuccessStatusCode();
        }

        public async Task SetCacheAsync(bool enabled, CancellationToken ct)
        {
            using HttpResponseMessage reply = await _proxy.PutAsJsonAsync(
                "/proxy/admin/cache", new CacheSettingsResource { Enabled = enabled }, ct);
            reply.EnsureSuccessStatusCode();
        }

        // Null when the target is not a proxy (a warehouse node has no /metrics), which
        // is not a failure of the run.
        public static async Task<ProxyMetricsResource?> TryReadMetricsAsync(HttpClient proxy, CancellationToken ct)
        {
            try
            {
                using HttpResponseMessage reply = await proxy.GetAsync("/metrics", ct);
                if (!reply.IsSuccessStatusCode)
                {
                    return null;
                }
                return JsonSerializer.Deserialize<ProxyMetricsResource>(await reply.Content.ReadAsStringAsync(ct), Json);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
            {
                return null;
            }
        }

        public Task<ProxyMetricsResource?> TryReadMetricsAsync(CancellationToken ct) => TryReadMetricsAsync(_proxy, ct);
    }
}
