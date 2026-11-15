using http_contracts.Configuration;
using System.Globalization;

namespace LoadTest
{
    // Settings of the evidence run (dotnet run --project tools/LoadTest -- --scenarios).
    public sealed class ScenarioSettings
    {
        // The node that is made slow or unavailable, reached directly and not through
        // the proxy, because through the proxy /admin/fault would land on whichever node
        // round robin picks.
        public required Uri FaultNode { get; init; }

        // Where the result files go; by default a new folder per run under doc/results.
        public required string ResultsDirectory { get; init; }

        // Pause after changing the conditions and before measuring, longer than the
        // breaker open period, so a breaker opened by the previous scenario has expired.
        public required TimeSpan Settle { get; init; }

        public required int SlowLatencyMs { get; init; }
        public required IReadOnlyList<Scenario> Scenarios { get; init; }

        public static ScenarioSettings FromEnvironment(EnvironmentReader environment, DateTimeOffset now)
        {
            ArgumentNullException.ThrowIfNull(environment);
            string stamp = now.ToLocalTime().ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            IReadOnlyList<string> names = environment.List("LOAD_SCENARIOS");
            return new ScenarioSettings
            {
                FaultNode = ParseUri(environment.Text("LOAD_FAULT_NODE_URL", "http://localhost:7001")),
                ResultsDirectory = environment.Text("LOAD_RESULTS_DIR", Path.Combine("doc", "results", stamp)),
                Settle = environment.Milliseconds("LOAD_SETTLE_MS", TimeSpan.FromSeconds(6)),
                SlowLatencyMs = environment.Integer("LOAD_SLOW_MS", 3000),
                Scenarios = names.Count == 0 ? Scenario.All : names.Select(Scenario.Parse).ToList(),
            };
        }

        private static Uri ParseUri(string value)
        {
            if (!Uri.TryCreate(value.Trim(), UriKind.Absolute, out Uri? uri))
            {
                throw new InvalidDataException($"LOAD_FAULT_NODE_URL is not an address: '{value}'");
            }
            return uri;
        }
    }
}
