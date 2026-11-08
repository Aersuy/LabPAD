using http_contracts.Contracts;

namespace http_contracts.Metrics
{
    // Pure percentile math over a latency sample. Deterministic: the caller
    // collects the samples, this only summarizes them.
    public static class Percentiles
    {
        // Nearest-rank percentile (no interpolation): the value at ceil(q * n).
        // Reporting a latency that was actually observed is the common choice for p95/p99.
        public static double Quantile(IReadOnlyList<double> sortedAscending, double quantile)
        {
            ArgumentNullException.ThrowIfNull(sortedAscending);
            if (sortedAscending.Count == 0)
            {
                throw new ArgumentException("Percentile of an empty sample", nameof(sortedAscending));
            }
            if (quantile < 0 || quantile > 1)
            {
                throw new ArgumentOutOfRangeException(nameof(quantile), quantile, "Quantile must be in [0, 1]");
            }
            int rank = (int)Math.Ceiling(quantile * sortedAscending.Count);
            return sortedAscending[Math.Clamp(rank - 1, 0, sortedAscending.Count - 1)];
        }

        // Empty sample is an expected state (no traffic yet), not an error:
        // it summarizes to a zeroed row with Count = 0.
        public static LatencySummaryResource Summarize(IEnumerable<double> samples)
        {
            ArgumentNullException.ThrowIfNull(samples);
            double[] sorted = samples.ToArray();
            if (sorted.Length == 0)
            {
                return new LatencySummaryResource();
            }
            Array.Sort(sorted);
            return BuildSummary(sorted);
        }

        private static LatencySummaryResource BuildSummary(double[] sortedAscending) => new()
        {
            Count = sortedAscending.Length,
            MinMs = sortedAscending[0],
            P50Ms = Quantile(sortedAscending, 0.50),
            P95Ms = Quantile(sortedAscending, 0.95),
            P99Ms = Quantile(sortedAscending, 0.99),
            MaxMs = sortedAscending[^1],
            AvgMs = sortedAscending.Average(),
        };
    }
}
