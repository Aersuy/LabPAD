using http_contracts.Configuration;
using http_contracts.Contracts;
using WarehouseMcp.Configuration;
using WarehouseMcp.Tools;

namespace UnitTests.Mcp
{
    public class McpSettingsTests
    {
        private static EnvironmentReader Reader(params (string Key, string Value)[] values) =>
            new(values.ToDictionary(pair => pair.Key, pair => (string?)pair.Value, StringComparer.OrdinalIgnoreCase));

        private const string Token = "abcdefghij0123456789";

        // Reachable from the internet: without a secret the server must not start.
        [Fact]
        public void AMissingTokenIsRejected()
        {
            Assert.Throws<InvalidDataException>(() => McpSettings.FromEnvironment(Reader()));
        }

        [Fact]
        public void AShortTokenIsRejected()
        {
            Assert.Throws<InvalidDataException>(
                () => McpSettings.FromEnvironment(Reader(("MCP_ACCESS_TOKEN", "short"))));
        }

        // The token is a URL segment.
        [Fact]
        public void ATokenWithUrlCharactersIsRejected()
        {
            Assert.Throws<InvalidDataException>(
                () => McpSettings.FromEnvironment(Reader(("MCP_ACCESS_TOKEN", "abcdefghij/123456789?"))));
        }

        [Fact]
        public void AnonymousAccessMustBeAskedForExplicitly()
        {
            McpSettings settings = McpSettings.FromEnvironment(Reader(("MCP_ALLOW_ANONYMOUS", "true")));

            Assert.True(settings.AllowAnonymous);
        }

        [Fact]
        public void TheDefaultsPointAtTheProxyOfTheComposeNetwork()
        {
            McpSettings settings = McpSettings.FromEnvironment(Reader(("MCP_ACCESS_TOKEN", Token)));

            Assert.Equal(new Uri("http://proxy:7000"), settings.WarehouseUrl);
            Assert.Equal(7100, settings.BindPort);
            Assert.True(settings.OperationsEnabled);
            Assert.Empty(settings.Nodes);
            Assert.Equal("local", settings.Version);
        }

        [Fact]
        public void TheNodesAreParsedByName()
        {
            McpSettings settings = McpSettings.FromEnvironment(Reader(
                ("MCP_ACCESS_TOKEN", Token),
                ("MCP_NODES", "dw-1=http://10.0.1.20:7001, dw-2=http://10.0.1.20:7002")));

            Assert.Equal(["dw-1", "dw-2"], settings.Nodes.Select(n => n.Name));
            Assert.Equal(new Uri("http://10.0.1.20:7002"), settings.Nodes[1].BaseUri);
        }

        [Theory]
        [InlineData("dw-1")]
        [InlineData("=http://x:1")]
        [InlineData("dw-1=ftp://x")]
        public void AMalformedNodeIsRejected(string entry)
        {
            Assert.Throws<InvalidDataException>(() => McpSettings.FromEnvironment(Reader(
                ("MCP_ACCESS_TOKEN", Token), ("MCP_NODES", entry))));
        }
    }

    public class SystemDiagnosisTests
    {
        private static readonly HealthResource Node = new() { Node = "dw-1", Status = "ok" };

        private static UpstreamStateResource Upstream(string name, string breaker = "Closed", long ok = 100, long failed = 0, double p95 = 10) =>
            new()
            {
                Name = name,
                BreakerState = breaker,
                Successes = ok,
                Failures = failed,
                Latency = new LatencySummaryResource { P95Ms = p95 },
            };

        private static ProxyMetricsResource Metrics(params UpstreamStateResource[] upstreams) => new()
        {
            Upstreams = upstreams.ToList(),
            EndToEnd = new LatencySummaryResource { P95Ms = 20 },
        };

        [Fact]
        public void AllClosedAndFastIsHealthy()
        {
            HealthReport report = SystemDiagnosis.Evaluate(true, Node, Metrics(Upstream("dw-1"), Upstream("dw-2")), null);

            Assert.Equal("healthy", report.Verdict);
            Assert.Empty(report.Findings);
        }

        [Fact]
        public void AnOpenBreakerDegradesAndNamesTheNode()
        {
            HealthReport report = SystemDiagnosis.Evaluate(true, Node, Metrics(Upstream("dw-1"), Upstream("dw-2", "Open")), null);

            Assert.Equal("degraded", report.Verdict);
            Assert.Contains(report.Findings, f => f.Contains("dw-2") && f.Contains("Open"));
        }

        [Fact]
        public void AFailingNodeIsReportedWithItsRate()
        {
            HealthReport report = SystemDiagnosis.Evaluate(true, Node, Metrics(Upstream("dw-3", ok: 80, failed: 20)), null);

            Assert.Contains(report.Findings, f => f.Contains("dw-3") && f.Contains("20%"));
            Assert.Equal(20, Assert.Single(report.Upstreams).FailurePercent);
        }

        [Fact]
        public void ASlowNodeIsReported()
        {
            HealthReport report = SystemDiagnosis.Evaluate(true, Node, Metrics(Upstream("dw-1", p95: 1500)), null);

            Assert.Contains(report.Findings, f => f.Contains("dw-1") && f.Contains("p95"));
        }

        [Fact]
        public void CacheBackendErrorsPointAtRedis()
        {
            ProxyMetricsResource metrics = Metrics(Upstream("dw-1"));
            metrics.CacheBackendErrors = 3;

            HealthReport report = SystemDiagnosis.Evaluate(true, Node, metrics, null);

            Assert.Contains(report.Findings, f => f.Contains("Redis"));
        }

        [Fact]
        public void NoNodeAnsweringIsDown()
        {
            HealthReport report = SystemDiagnosis.Evaluate(true, null, Metrics(Upstream("dw-1", "Open")), null);

            Assert.Equal("down", report.Verdict);
        }

        [Fact]
        public void AProxyThatDoesNotAnswerIsDown()
        {
            HealthReport report = SystemDiagnosis.Evaluate(false, null, null, "connection refused");

            Assert.Equal("down", report.Verdict);
            Assert.Contains(report.Findings, f => f.Contains("connection refused"));
        }

        [Fact]
        public void AnActiveFaultIsReported()
        {
            var faulty = new HealthResource { Node = "dw-2", Status = "ok", FaultActive = true };

            HealthReport report = SystemDiagnosis.Evaluate(true, faulty, Metrics(Upstream("dw-2")), null);

            Assert.Contains(report.Findings, f => f.Contains("dw-2") && f.Contains("fault"));
        }
    }
}
