using http_contracts.Contracts;
using http_contracts.Metrics;

namespace UnitTests.Http
{
    public class PercentilesTests
    {
        [Fact]
        public void Quantile_UsesNearestRank_SoTheValueWasObserved()
        {
            double[] sorted = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10];

            Assert.Equal(5, Percentiles.Quantile(sorted, 0.50));
            Assert.Equal(10, Percentiles.Quantile(sorted, 0.95));
            Assert.Equal(10, Percentiles.Quantile(sorted, 0.99));
        }

        [Fact]
        public void Quantile_OfZero_IsTheSmallestSample()
        {
            Assert.Equal(1, Percentiles.Quantile([1, 2, 3], 0));
        }

        [Fact]
        public void Quantile_OfASingleSample_IsThatSample()
        {
            Assert.Equal(42, Percentiles.Quantile([42], 0.99));
        }

        [Fact]
        public void Quantile_OfAnEmptySample_Throws()
        {
            Assert.Throws<ArgumentException>(() => Percentiles.Quantile([], 0.5));
        }

        [Theory]
        [InlineData(-0.1)]
        [InlineData(1.1)]
        public void Quantile_OutsideTheUnitRange_Throws(double quantile)
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => Percentiles.Quantile([1, 2], quantile));
        }

        [Fact]
        public void Summarize_SortsTheSamplesItself()
        {
            LatencySummaryResource summary = Percentiles.Summarize([30, 10, 20]);

            Assert.Equal(3, summary.Count);
            Assert.Equal(10, summary.MinMs);
            Assert.Equal(20, summary.P50Ms);
            Assert.Equal(30, summary.MaxMs);
            Assert.Equal(20, summary.AvgMs);
        }

        // No traffic yet is an expected state, not an error.
        [Fact]
        public void Summarize_OfNoSamples_IsAZeroedRow()
        {
            LatencySummaryResource summary = Percentiles.Summarize([]);

            Assert.Equal(0, summary.Count);
            Assert.Equal(0, summary.P99Ms);
        }

        // p99 has to stay on the tail: the slowest percent of a hundred requests must
        // show up there instead of being averaged away.
        [Fact]
        public void Summarize_KeepsTheSlowTailVisible()
        {
            double[] samples = [.. Enumerable.Repeat(10.0, 98), 900.0, 900.0];

            LatencySummaryResource summary = Percentiles.Summarize(samples);

            Assert.Equal(10, summary.P50Ms);
            Assert.Equal(10, summary.P95Ms);
            Assert.Equal(900, summary.P99Ms);
        }

        // A single slow request in a hundred is below the p99 rank, so it only shows
        // in the maximum. Knowing which of the two it is matters when reading a report.
        [Fact]
        public void Summarize_PutsASingleOutlierInTheMaximumNotInP99()
        {
            double[] samples = [.. Enumerable.Repeat(10.0, 99), 900.0];

            LatencySummaryResource summary = Percentiles.Summarize(samples);

            Assert.Equal(10, summary.P99Ms);
            Assert.Equal(900, summary.MaxMs);
        }
    }
}
