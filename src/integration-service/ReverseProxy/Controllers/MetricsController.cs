using http_contracts.Contracts;
using Microsoft.AspNetCore.Mvc;
using ReverseProxy.Metrics;
using ReverseProxy.Routing;

namespace ReverseProxy.Controllers
{
    // The only paths the proxy answers itself. Everything else is forwarded, so the
    // warehouse API stays reachable through the proxy unchanged.
    [ApiController]
    [FormatFilter]
    [Produces("application/json", "application/xml")]
    public sealed class MetricsController : ControllerBase
    {
        private readonly MetricsReporter _reporter;
        private readonly UpstreamPool _pool;

        public MetricsController(MetricsReporter reporter, UpstreamPool pool)
        {
            _reporter = reporter;
            _pool = pool;
        }

        [HttpGet("metrics")]
        public async Task<ActionResult<ProxyMetricsResource>> Metrics() => Ok(await _reporter.ReportAsync());

        [HttpGet("proxy/health")]
        public ActionResult<HealthResource> Health() => Ok(new HealthResource
        {
            Node = "proxy",
            Status = "ok",
            FaultActive = false,
        });

        // Breaker state per node, the quickest way to see which warehouse the proxy
        // currently trusts.
        [HttpGet("proxy/upstreams")]
        public ActionResult<List<UpstreamStateResource>> Upstreams() =>
            Ok(_pool.All.Select(upstream => upstream.Describe()).ToList());
    }
}
