using http_contracts.Contracts;

namespace WarehouseMcp.Tools
{
    public sealed record UpstreamSummary(
        string Name, string BreakerState, long Successes, long Failures, double FailurePercent, int InFlight, double P95Ms);

    public sealed record HealthReport(
        string Verdict,
        bool ProxyUp,
        bool WarehouseAnswering,
        string? WarehouseNode,
        IReadOnlyList<UpstreamSummary> Upstreams,
        long CachedEntries,
        double CacheHitRatio,
        long CacheBackendErrors,
        double EndToEndP95Ms,
        long FailedRequests,
        IReadOnlyList<string> Findings);

    // Turns the raw state of the system into findings a person (or Claude) can act on.
    // Pure, so the rules are tested without a running system. The thresholds are the
    // ones that matter for this system: the proxy's breaker, its cache backend (Redis /
    // Memorystore) and the end-to-end latency against the upstream timeout.
    public static class SystemDiagnosis
    {
        public const double SlowP95Ms = 1000;
        public const double FailingPercent = 5;

        public static HealthReport Evaluate(
            bool proxyUp, HealthResource? warehouse, ProxyMetricsResource? metrics, string? metricsError)
        {
            var findings = new List<string>();
            if (!proxyUp)
            {
                findings.Add("The reverse proxy does not answer: nothing is reachable from outside.");
            }
            if (warehouse is null)
            {
                findings.Add("No warehouse node answered through the proxy (/health): writes and reads fail.");
            }
            else if (warehouse.FaultActive)
            {
                findings.Add($"{warehouse.Node} has fault injection active (/admin/fault): it is slow or failing on purpose.");
            }

            List<UpstreamSummary> upstreams = metrics?.Upstreams.Select(Summarize).ToList() ?? [];
            foreach (UpstreamSummary upstream in upstreams)
            {
                if (!string.Equals(upstream.BreakerState, "Closed", StringComparison.OrdinalIgnoreCase))
                {
                    findings.Add($"{upstream.Name}: circuit breaker is {upstream.BreakerState}, the proxy is avoiding this node.");
                }
                else if (upstream.FailurePercent >= FailingPercent && upstream.Failures > 0)
                {
                    findings.Add($"{upstream.Name}: {upstream.FailurePercent:0.#}% of the attempts failed.");
                }
                if (upstream.P95Ms >= SlowP95Ms)
                {
                    findings.Add($"{upstream.Name}: p95 latency {upstream.P95Ms:0} ms, slow enough to hit the proxy's upstream timeout.");
                }
            }

            if (metrics is null)
            {
                findings.Add($"Proxy metrics unavailable: {metricsError ?? "no answer"}.");
            }
            else
            {
                if (metrics.CacheBackendErrors > 0)
                {
                    findings.Add($"The cache backend (Redis / Memorystore) failed {metrics.CacheBackendErrors} times: reads are served by the nodes, uncached.");
                }
                if (metrics.EndToEnd.P95Ms >= SlowP95Ms)
                {
                    findings.Add($"End-to-end p95 is {metrics.EndToEnd.P95Ms:0} ms.");
                }
                if (metrics.FailedRequests > 0)
                {
                    findings.Add($"{metrics.FailedRequests} client requests failed since the proxy started.");
                }
                if (metrics.BulkheadRejections > 0)
                {
                    findings.Add($"{metrics.BulkheadRejections} requests were rejected by the bulkhead (too many in flight).");
                }
            }

            string verdict = !proxyUp || warehouse is null
                ? "down"
                : findings.Count == 0 ? "healthy" : "degraded";

            return new HealthReport(
                verdict,
                proxyUp,
                warehouse is not null,
                warehouse?.Node,
                upstreams,
                metrics?.CachedEntries ?? 0,
                metrics?.CacheHitRatio ?? 0,
                metrics?.CacheBackendErrors ?? 0,
                metrics?.EndToEnd.P95Ms ?? 0,
                metrics?.FailedRequests ?? 0,
                findings);
        }

        private static UpstreamSummary Summarize(UpstreamStateResource upstream)
        {
            long attempts = upstream.Successes + upstream.Failures;
            double failurePercent = attempts == 0 ? 0 : 100.0 * upstream.Failures / attempts;
            return new UpstreamSummary(
                upstream.Name, upstream.BreakerState, upstream.Successes, upstream.Failures,
                Math.Round(failurePercent, 1), upstream.InFlight, upstream.Latency.P95Ms);
        }
    }
}
