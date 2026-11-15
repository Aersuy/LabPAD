using http_contracts.Contracts;
using System.Globalization;

namespace LoadTest
{
    // Prints the run so the numbers can be copied into the lab report.
    public static class ConsoleReportWriter
    {
        public static void Write(LoadSettings settings, LoadReportResult report)
        {
            ArgumentNullException.ThrowIfNull(settings);
            ArgumentNullException.ThrowIfNull(report);
            WriteHeader(settings);
            Console.WriteLine($"requests      {report.Total} ({report.Failed} failed)");
            Console.WriteLine($"throughput    {report.RequestsPerSecond.ToString("F1", CultureInfo.InvariantCulture)} req/s");
            WriteLatency("overall", report.Latency);
            foreach (OperationReport operation in report.Operations)
            {
                WriteLatency($"{operation.Operation} ({operation.Failed} failed)", operation.Latency);
            }
            WriteStatusCodes(report.StatusCodes);
        }

        public static void WriteProxyMetrics(ProxyMetricsResource metrics)
        {
            ArgumentNullException.ThrowIfNull(metrics);
            Console.WriteLine();
            Console.WriteLine("-- proxy side --");
            Console.WriteLine($"cache         {metrics.CacheHits} hits / {metrics.CacheMisses} misses" +
                $" (ratio {metrics.CacheHitRatio.ToString("P1", CultureInfo.InvariantCulture)}), {metrics.CacheInvalidations} invalidations, {metrics.CacheStoresSkipped} stores skipped");
            Console.WriteLine($"upstream      {metrics.UpstreamAttempts} attempts, {metrics.UpstreamFailures} failures, {metrics.Retries} retries, {metrics.RetriesSuppressed} not retried");
            Console.WriteLine($"clients       {metrics.ClientConnectionsAccepted} connections accepted, {metrics.ClientConnectionsOpen} open, " +
                $"{metrics.RequestsPerClientConnection.ToString("F1", CultureInfo.InvariantCulture)} requests per connection");
            Console.WriteLine($"shed          {metrics.BreakerShortCircuits} short circuited, {metrics.BulkheadRejections} rejected, {metrics.FailedRequests} failed");
            WriteLatency("proxy end to end", metrics.EndToEnd);
            foreach (UpstreamStateResource upstream in metrics.Upstreams)
            {
                WriteLatency($"{upstream.Name} [{upstream.BreakerState}] {upstream.Successes}ok/{upstream.Failures}err", upstream.Latency);
            }
        }

        private static void WriteHeader(LoadSettings settings)
        {
            Console.WriteLine();
            Console.WriteLine($"-- load against {settings.Endpoint.BaseAddress} --");
            Console.WriteLine($"clients       {settings.Concurrency}, {settings.ReadPercent}% reads, {settings.Endpoint.Format} payloads");
            Console.WriteLine($"window        {settings.Duration.TotalSeconds:F0}s after {settings.Warmup.TotalSeconds:F0}s warmup");
        }

        private static void WriteLatency(string label, LatencySummaryResource latency) =>
            Console.WriteLine(
                $"{label,-28} n={latency.Count,-7} p50={Format(latency.P50Ms)} p95={Format(latency.P95Ms)} p99={Format(latency.P99Ms)} max={Format(latency.MaxMs)}");

        private static void WriteStatusCodes(IReadOnlyList<KeyValuePair<int, long>> statusCodes)
        {
            IEnumerable<string> parts = statusCodes.Select(entry =>
                $"{(entry.Key == 0 ? "no answer" : entry.Key.ToString(CultureInfo.InvariantCulture))}={entry.Value}");
            Console.WriteLine($"statuses      {string.Join(", ", parts)}");
        }

        private static string Format(double milliseconds) =>
            $"{milliseconds.ToString("F1", CultureInfo.InvariantCulture)}ms";
    }
}
