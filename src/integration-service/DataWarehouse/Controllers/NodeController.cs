using DataWarehouse.Configuration;
using DataWarehouse.Infrastructure;
using http_contracts.Contracts;
using Microsoft.AspNetCore.Mvc;
using shared.Logging;

namespace DataWarehouse.Controllers
{
    // Health probe for manual checks (the proxy does not poll it, it relies on its
    // breakers), and the control plane that makes this node slow or unavailable on
    // purpose. /admin is never faulted, so the
    // degradation can always be switched back off.
    [ApiController]
    [FormatFilter]
    [Produces("application/json", "application/xml")]
    public sealed class NodeController : ControllerBase
    {
        private readonly WarehouseSettings _settings;
        private readonly FaultState _faults;
        private readonly FileLogger _logger;

        public NodeController(WarehouseSettings settings, FaultState faults, FileLogger logger)
        {
            _settings = settings;
            _faults = faults;
            _logger = logger;
        }

        [HttpGet("health")]
        public ActionResult<HealthResource> Health() => Ok(new HealthResource
        {
            Node = _settings.NodeName,
            Status = "ok",
            FaultActive = _faults.Current.IsActive,
        });

        [HttpGet("admin/fault")]
        public ActionResult<FaultStateResource> GetFault() => Ok(Describe(_faults.Current));

        [HttpPost("admin/fault")]
        public ActionResult<FaultStateResource> SetFault([FromBody] FaultRequest? request)
        {
            FaultSettings settings = request is null
                ? FaultSettings.None
                : FaultSettings.Create(request.LatencyMs, request.FailurePercent);
            _faults.Set(settings);
            _logger.Log("Warehouse", "Warning",
                $"Fault profile set to {settings.Latency.TotalMilliseconds}ms / {settings.FailurePercent}% failures");
            return Ok(Describe(settings));
        }

        private FaultStateResource Describe(FaultSettings settings) => new()
        {
            Node = _settings.NodeName,
            LatencyMs = (int)settings.Latency.TotalMilliseconds,
            FailurePercent = settings.FailurePercent,
        };
    }
}
