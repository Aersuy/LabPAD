using http_contracts.Client;
using http_contracts.Contracts;

namespace LoadTest
{
    public sealed record ScenarioResult(
        Scenario Scenario,
        DateTimeOffset StartedAt,
        DateTimeOffset EndedAt,
        LoadReportResult Client,
        ProxyMetricsDelta? Proxy,
        ProxyMetricsResource? ProxyBefore,
        ProxyMetricsResource? ProxyAfter);

    // Runs every scenario against the same running stack: sets the condition of the
    // faulted node and the proxy cache, lets the system settle, measures, and writes
    // the result files. The node and the cache are put back to normal at the end, even
    // when a scenario fails, so a broken run does not leave dw-1 degraded.
    public sealed class ScenarioRunner
    {
        private readonly LoadSettings _load;
        private readonly ScenarioSettings _settings;
        private readonly StackControl _control;

        public ScenarioRunner(LoadSettings load, ScenarioSettings settings, StackControl control)
        {
            _load = load;
            _settings = settings;
            _control = control;
        }

        public async Task<IReadOnlyList<ScenarioResult>> RunAsync(CancellationToken ct)
        {
            Directory.CreateDirectory(_settings.ResultsDirectory);
            var results = new List<ScenarioResult>();
            try
            {
                foreach (Scenario scenario in _settings.Scenarios)
                {
                    ScenarioResult result = await RunOneAsync(scenario, ct);
                    ResultFiles.WriteScenario(_settings.ResultsDirectory, result);
                    results.Add(result);
                }
            }
            finally
            {
                await RestoreAsync();
                ResultFiles.WriteSummary(_settings.ResultsDirectory, _load, _settings, results);
            }
            return results;
        }

        private async Task<ScenarioResult> RunOneAsync(Scenario scenario, CancellationToken ct)
        {
            Console.WriteLine();
            Console.WriteLine($"== {scenario.Name}: dw-1 {scenario.Node}, cache {(scenario.CacheEnabled ? "on" : "off")} ==");
            await _control.SetNodeConditionAsync(scenario.Node, _settings.SlowLatencyMs, ct);
            await _control.SetCacheAsync(scenario.CacheEnabled, ct);
            await Task.Delay(_settings.Settle, ct);

            ProxyMetricsResource? before = await _control.TryReadMetricsAsync(ct);
            DateTimeOffset startedAt = DateTimeOffset.UtcNow;

            // A fresh client per scenario, so its connections to the proxy are counted
            // in this scenario and not carried over from the previous one.
            using HttpClient http = WarehouseClientFactory.CreateHttpClient(_load.Endpoint);
            var generator = new LoadGenerator(new WarehouseClient(http, _load.Endpoint.Format), _load);
            LoadReportResult report = await generator.RunAsync(ct);

            DateTimeOffset endedAt = DateTimeOffset.UtcNow;
            ProxyMetricsResource? after = await _control.TryReadMetricsAsync(ct);

            ConsoleReportWriter.Write(_load, report);
            if (after is not null)
            {
                ConsoleReportWriter.WriteProxyMetrics(after);
            }
            return new ScenarioResult(
                scenario, startedAt, endedAt, report, ProxyMetricsDelta.Between(before, after), before, after);
        }

        private async Task RestoreAsync()
        {
            try
            {
                await _control.SetNodeConditionAsync(NodeCondition.Healthy, 0, CancellationToken.None);
                await _control.SetCacheAsync(true, CancellationToken.None);
            }
            catch (HttpRequestException ex)
            {
                Console.WriteLine($"Could not restore the stack: {ex.Message}");
            }
        }
    }
}
