using http_contracts.Client;
using http_contracts.Configuration;

namespace LoadTest
{
    // What load to generate. Everything is configurable because the point of the run
    // is to compare p50/p95/p99 between a healthy system and a degraded one.
    public sealed class LoadSettings
    {
        public required ClientEndpointSettings Endpoint { get; init; }
        public required int Concurrency { get; init; }
        public required TimeSpan Duration { get; init; }

        // Samples from the warmup are discarded: the first requests pay for the
        // connection setup and the cold cache, which would skew the percentiles.
        public required TimeSpan Warmup { get; init; }
        public required int ReadPercent { get; init; }
        public required string Subject { get; init; }
        public required int PageLimit { get; init; }
        public required int Seed { get; init; }

        public static LoadSettings FromEnvironment(EnvironmentReader environment)
        {
            ArgumentNullException.ThrowIfNull(environment);
            return new LoadSettings
            {
                Endpoint = ClientEndpointSettings.Create(
                    environment.Text("WAREHOUSE_URL", "http://localhost:7000"),
                    environment.Text("WAREHOUSE_FORMAT", "json"),
                    environment.Integer("WAREHOUSE_TIMEOUT_MS", 10000)),
                Concurrency = Positive(environment.Integer("LOAD_CONCURRENCY", 32), "LOAD_CONCURRENCY"),
                Duration = environment.Milliseconds("LOAD_DURATION_MS", TimeSpan.FromSeconds(20)),
                Warmup = environment.Milliseconds("LOAD_WARMUP_MS", TimeSpan.FromSeconds(2)),
                ReadPercent = Percent(environment.Integer("LOAD_READ_PERCENT", 80)),
                Subject = environment.Text("LOAD_SUBJECT", "load"),
                PageLimit = Positive(environment.Integer("LOAD_PAGE_LIMIT", 20), "LOAD_PAGE_LIMIT"),
                Seed = environment.Integer("LOAD_SEED", 1),
            };
        }

        private static int Positive(int value, string name)
        {
            if (value < 1)
            {
                throw new InvalidDataException($"{name} must be at least 1");
            }
            return value;
        }

        private static int Percent(int value)
        {
            if (value < 0 || value > 100)
            {
                throw new InvalidDataException("LOAD_READ_PERCENT must be between 0 and 100");
            }
            return value;
        }
    }
}
