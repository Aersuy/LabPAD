using http_contracts.Client;
using http_contracts.Configuration;
using http_contracts.Contracts;
using LoadTest;

// Load generator for part 3. It drives the proxy the way the clients do and prints
// p50/p95/p99, so the same run can be compared with a warehouse node made slow or
// unavailable through POST /admin/fault.
//
//   dotnet run --project tools/LoadTest -c Release                  one run, printed
//   dotnet run --project tools/LoadTest -c Release -- --scenarios   every scenario
//     (dw-1 healthy / slow / unavailable, each with and without the proxy cache),
//     with the result files written under doc/results/<timestamp>/
EnvironmentReader environment = EnvironmentReader.FromProcess();
LoadSettings settings = LoadSettings.FromEnvironment(environment);

if (args.Contains("--scenarios", StringComparer.OrdinalIgnoreCase))
{
    ScenarioSettings scenarios = ScenarioSettings.FromEnvironment(environment, DateTimeOffset.Now);
    using HttpClient proxy = WarehouseClientFactory.CreateHttpClient(settings.Endpoint);
    using HttpClient faultNode = new() { BaseAddress = scenarios.FaultNode, Timeout = TimeSpan.FromSeconds(10) };
    var runner = new ScenarioRunner(settings, scenarios, new StackControl(proxy, faultNode));
    await runner.RunAsync(CancellationToken.None);
    return;
}

using HttpClient http = WarehouseClientFactory.CreateHttpClient(settings.Endpoint);
var generator = new LoadGenerator(new WarehouseClient(http, settings.Endpoint.Format), settings);

LoadReportResult report = await generator.RunAsync(CancellationToken.None);
ConsoleReportWriter.Write(settings, report);

// The target may be a warehouse node instead of the proxy, in which case there are
// no proxy metrics to read and that is not a failure of the run.
ProxyMetricsResource? metrics = await StackControl.TryReadMetricsAsync(http, CancellationToken.None);
if (metrics is not null)
{
    ConsoleReportWriter.WriteProxyMetrics(metrics);
}
