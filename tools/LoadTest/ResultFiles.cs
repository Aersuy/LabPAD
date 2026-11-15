using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LoadTest
{
    // The evidence of a run, as files that can be committed next to the report: one
    // JSON per scenario (client side percentiles, proxy counters before, after and the
    // difference), a summary table in markdown and the same table as CSV.
    public static class ResultFiles
    {
        private static readonly JsonSerializerOptions Json = new()
        {
            WriteIndented = true,
            Converters = { new JsonStringEnumConverter() },
        };

        public static void WriteScenario(string directory, ScenarioResult result)
        {
            ArgumentNullException.ThrowIfNull(result);
            string path = Path.Combine(directory, $"{result.Scenario.Name}.json");
            File.WriteAllText(path, JsonSerializer.Serialize(result, Json));
        }

        public static void WriteSummary(
            string directory, LoadSettings load, ScenarioSettings settings, IReadOnlyList<ScenarioResult> results)
        {
            File.WriteAllText(Path.Combine(directory, "summary.md"), Markdown(load, settings, results));
            File.WriteAllText(Path.Combine(directory, "summary.csv"), Csv(results));
            Console.WriteLine();
            Console.WriteLine($"Results written to {Path.GetFullPath(directory)}");
        }

        private static string Markdown(LoadSettings load, ScenarioSettings settings, IReadOnlyList<ScenarioResult> results)
        {
            var text = new StringBuilder();
            text.AppendLine("# Rezultate LoadTest");
            text.AppendLine();
            text.AppendLine($"Rulat: {DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture)}");
            text.AppendLine($"Tinta: {load.Endpoint.BaseAddress}, nodul degradat: {settings.FaultNode}");
            text.AppendLine($"Incarcare: {load.Concurrency} clienti, {load.ReadPercent}% citiri, {load.Endpoint.Format}, " +
                $"fereastra {load.Duration.TotalSeconds:F0}s dupa {load.Warmup.TotalSeconds:F0}s warmup, " +
                $"pauza intre scenarii {settings.Settle.TotalSeconds:F0}s, nod lent = {settings.SlowLatencyMs}ms");
            text.AppendLine();
            text.AppendLine("Latentele sunt masurate de client (end-to-end prin proxy), contoarele proxy-ului sunt diferenta");
            text.AppendLine("dintre `/metrics` dupa si inainte de scenariu.");
            text.AppendLine();
            text.AppendLine("| Scenariu | dw-1 | Cache | req/s | p50 | p95 | p99 | max | esuate | hit ratio | incercari upstream | esecuri upstream | retry | short-circuit | req/conexiune |");
            text.AppendLine("| --- | --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |");
            foreach (ScenarioResult result in results)
            {
                ProxyMetricsDelta? proxy = result.Proxy;
                text.AppendLine(
                    $"| {result.Scenario.Name} | {result.Scenario.Node} | {(result.Scenario.CacheEnabled ? "da" : "nu")} " +
                    $"| {Number(result.Client.RequestsPerSecond)} | {Ms(result.Client.Latency.P50Ms)} | {Ms(result.Client.Latency.P95Ms)} " +
                    $"| {Ms(result.Client.Latency.P99Ms)} | {Ms(result.Client.Latency.MaxMs)} | {result.Client.Failed} " +
                    $"| {Percent(proxy?.CacheHitRatio)} | {Count(proxy?.UpstreamAttempts)} | {Count(proxy?.UpstreamFailures)} " +
                    $"| {Count(proxy?.Retries)} | {Count(proxy?.BreakerShortCircuits)} | {Number(proxy?.RequestsPerClientConnection)} |");
            }
            text.AppendLine();
            text.AppendLine("Pe operatii (citirile sunt cele pe care le serveste cache-ul):");
            text.AppendLine();
            text.AppendLine("| Scenariu | Operatie | n | esuate | p50 | p95 | p99 |");
            text.AppendLine("| --- | --- | ---: | ---: | ---: | ---: | ---: |");
            foreach (ScenarioResult result in results)
            {
                foreach (OperationReport operation in result.Client.Operations)
                {
                    text.AppendLine(
                        $"| {result.Scenario.Name} | {operation.Operation} | {operation.Total} | {operation.Failed} " +
                        $"| {Ms(operation.Latency.P50Ms)} | {Ms(operation.Latency.P95Ms)} | {Ms(operation.Latency.P99Ms)} |");
                }
            }
            return text.ToString();
        }

        private static string Csv(IReadOnlyList<ScenarioResult> results)
        {
            var text = new StringBuilder();
            text.AppendLine("scenario,node,cache,requests,failed,rps,p50_ms,p95_ms,p99_ms,max_ms,cache_hit_ratio,upstream_attempts,upstream_failures,retries,retries_suppressed,breaker_short_circuits,bulkhead_rejections,client_connections,requests_per_connection");
            foreach (ScenarioResult result in results)
            {
                ProxyMetricsDelta? proxy = result.Proxy;
                text.AppendLine(string.Join(',',
                    result.Scenario.Name,
                    result.Scenario.Node,
                    result.Scenario.CacheEnabled ? "on" : "off",
                    result.Client.Total.ToString(CultureInfo.InvariantCulture),
                    result.Client.Failed.ToString(CultureInfo.InvariantCulture),
                    Number(result.Client.RequestsPerSecond),
                    Number(result.Client.Latency.P50Ms),
                    Number(result.Client.Latency.P95Ms),
                    Number(result.Client.Latency.P99Ms),
                    Number(result.Client.Latency.MaxMs),
                    Number(proxy?.CacheHitRatio),
                    Count(proxy?.UpstreamAttempts),
                    Count(proxy?.UpstreamFailures),
                    Count(proxy?.Retries),
                    Count(proxy?.RetriesSuppressed),
                    Count(proxy?.BreakerShortCircuits),
                    Count(proxy?.BulkheadRejections),
                    Count(proxy?.ClientConnections),
                    Number(proxy?.RequestsPerClientConnection)));
            }
            return text.ToString();
        }

        private static string Ms(double value) => $"{Number(value)}ms";

        private static string Number(double? value) =>
            value is double number ? number.ToString("F1", CultureInfo.InvariantCulture) : "-";

        private static string Percent(double? value) =>
            value is double ratio ? ratio.ToString("P1", CultureInfo.InvariantCulture) : "-";

        private static string Count(long? value) =>
            value is long count ? count.ToString(CultureInfo.InvariantCulture) : "-";
    }
}
