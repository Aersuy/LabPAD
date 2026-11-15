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
    //
    // The switch is local to the instance that is called; the entries it drops are the
    // shared ones. With more than one proxy instance, each one is switched on its own.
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
        public async Task<ActionResult<CacheSettingsResource>> Get() => Ok(await DescribeAsync());

        [HttpPut]
        public async Task<ActionResult<CacheSettingsResource>> Put([FromBody] CacheSettingsResource? request)
        {
            if (request is null)
            {
                return BadRequest();
            }
            await SwitchAsync(request.Enabled);
            return Ok(await DescribeAsync());
        }

        // The switch takes effect even when the backend is unreachable: only dropping
        // the shared entries needs it, and a backend that is down is holding nothing
        // that could still be served.
        private async Task SwitchAsync(bool enabled)
        {
            string state = enabled ? "on" : "off";
            try
            {
                await _cache.SetEnabledAsync(enabled);
            }
            catch (CacheBackendException ex)
            {
                _logger.Log("Proxy", "Warning",
                    $"Cache switched {state}, but its entries were not dropped: {ex.Message}");
                return;
            }
            _logger.Log("Proxy", "Warning", $"Cache switched {state}");
        }

        private async Task<CacheSettingsResource> DescribeAsync() => new()
        {
            Enabled = _cache.Enabled,
            Entries = await CountEntriesAsync(),
            TimeToLiveMs = _cache.TimeToLive.TotalMilliseconds,
        };

        private async Task<long> CountEntriesAsync()
        {
            try
            {
                return await _cache.CountAsync();
            }
            catch (CacheBackendException ex)
            {
                _logger.Log("Proxy", "Warning", $"The number of cached replies is unknown: {ex.Message}");
                return 0;
            }
        }
    }
}
