using http_contracts.Contracts;
using http_contracts.Metrics;

namespace LoadTest
{
    public sealed record OperationReport(
        LoadOperation Operation,
        long Total,
        long Failed,
        LatencySummaryResource Latency);

    public sealed record LoadReportResult(
        long Total,
        long Failed,
        double RequestsPerSecond,
        LatencySummaryResource Latency,
        IReadOnlyList<OperationReport> Operations,
        IReadOnlyList<KeyValuePair<int, long>> StatusCodes);

    // Pure aggregation of the measured samples. The client side percentiles are
    // computed here; the proxy reports its own on /metrics.
    public static class LoadReport
    {
        public static LoadReportResult Build(IReadOnlyList<LoadSample> samples, TimeSpan measuredFor)
        {
            ArgumentNullException.ThrowIfNull(samples);
            return new LoadReportResult(
                Total: samples.Count,
                Failed: samples.Count(sample => !sample.Succeeded),
                RequestsPerSecond: Throughput(samples.Count, measuredFor),
                Latency: Percentiles.Summarize(samples.Select(sample => sample.Milliseconds)),
                Operations: PerOperation(samples),
                StatusCodes: PerStatus(samples));
        }

        private static double Throughput(int count, TimeSpan measuredFor) =>
            measuredFor <= TimeSpan.Zero ? 0 : count / measuredFor.TotalSeconds;

        private static IReadOnlyList<OperationReport> PerOperation(IReadOnlyList<LoadSample> samples) =>
            samples
                .GroupBy(sample => sample.Operation)
                .OrderBy(group => group.Key)
                .Select(group => new OperationReport(
                    group.Key,
                    group.Count(),
                    group.Count(sample => !sample.Succeeded),
                    Percentiles.Summarize(group.Select(sample => sample.Milliseconds))))
                .ToList();

        // Status 0 means the request never got an answer.
        private static IReadOnlyList<KeyValuePair<int, long>> PerStatus(IReadOnlyList<LoadSample> samples) =>
            samples
                .GroupBy(sample => sample.StatusCode)
                .OrderBy(group => group.Key)
                .Select(group => new KeyValuePair<int, long>(group.Key, group.Count()))
                .ToList();
    }
}
