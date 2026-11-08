using http_contracts.Client;
using http_contracts.Configuration;
using http_contracts.Contracts;
using LoadTest;
using System.Text.Json;

// Load generator for part 3. It drives the proxy the way the clients do and prints
// p50/p95/p99, so the same run can be compared with a warehouse node made slow or
// unavailable through POST /admin/fault.
LoadSettings settings = LoadSettings.FromEnvironment(EnvironmentReader.FromProcess());

using HttpClient http = WarehouseClientFactory.CreateHttpClient(settings.Endpoint);
var generator = new LoadGenerator(new WarehouseClient(http, settings.Endpoint.Format), settings);

LoadReportResult report = await generator.RunAsync(CancellationToken.None);
ConsoleReportWriter.Write(settings, report);

ProxyMetricsResource? metrics = await TryReadProxyMetricsAsync(http);
if (metrics is not null)
{
    ConsoleReportWriter.WriteProxyMetrics(metrics);
}

// The target may be a warehouse node instead of the proxy, in which case there are
// no proxy metrics to read and that is not a failure of the run.
static async Task<ProxyMetricsResource?> TryReadProxyMetricsAsync(HttpClient http)
{
    try
    {
        using HttpResponseMessage reply = await http.GetAsync("/metrics");
        if (!reply.IsSuccessStatusCode)
        {
            return null;
        }
        return JsonSerializer.Deserialize<ProxyMetricsResource>(
            await reply.Content.ReadAsStringAsync(),
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
    }
    catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
    {
        return null;
    }
}
