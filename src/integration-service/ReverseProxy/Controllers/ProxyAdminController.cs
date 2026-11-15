using http_contracts.Contracts;
using Microsoft.AspNetCore.Mvc;
using ReverseProxy.Caching;
using shared.Logging;

namespace ReverseProxy.Controllers
{
    // Control plane of the proxy for the measurements, the counterpart of POST
    // /admin/fault on a warehouse node: the cache can be switched off and on without
    // restarting the proxy, so "with cache" and "without cache" run on the same stack.
    // Like /admin/fault it is a lab tool and has no authentication.
    [ApiController]
    [FormatFilter]
    [Produces("application/json", "application/xml")]
    [Route("proxy/admin/cache")]
    public sealed class ProxyAdminController : ControllerBase
    {
        private readonly ResponseCache _cache;
        private readonly FileLogger _logger;

        public ProxyAdminController(ResponseCache cache, FileLogger logger)
        {
            _cache = cache;
            _logger = logger;
        }

        [HttpGet]
        public ActionResult<CacheSettingsResource> Get() => Ok(Describe());

        [HttpPut]
        public ActionResult<CacheSettingsResource> Put([FromBody] CacheSettingsResource? request)
        {
            if (request is null)
            {
                return BadRequest();
            }
            _cache.Enabled = request.Enabled;
            _logger.Log("Proxy", "Warning", $"Cache switched {(request.Enabled ? "on" : "off")}");
            return Ok(Describe());
        }

        private CacheSettingsResource Describe() => new()
        {
            Enabled = _cache.Enabled,
            Entries = _cache.Count,
            TimeToLiveMs = _cache.TimeToLive.TotalMilliseconds,
        };
    }
}
