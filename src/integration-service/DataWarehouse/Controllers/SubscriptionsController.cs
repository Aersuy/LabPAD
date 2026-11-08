using DataWarehouse.Services;
using http_contracts.Contracts;
using Microsoft.AspNetCore.Mvc;

namespace DataWarehouse.Controllers
{
    // Durable subscription of one receiver. PUT because the receiver name is the
    // identity of the resource: resubscribing with the same name replaces its subjects.
    [ApiController]
    [FormatFilter]
    [Produces("application/json", "application/xml")]
    [Route("subscriptions")]
    public sealed class SubscriptionsController : ControllerBase
    {
        private readonly SubscriptionService _subscriptions;

        public SubscriptionsController(SubscriptionService subscriptions)
        {
            _subscriptions = subscriptions;
        }

        [HttpPut("{receiverName}")]
        public async Task<ActionResult<SubscriptionResource>> Put(
            string receiverName, [FromBody] SubscriptionResource? subscription)
        {
            SubscriptionResource stored = await _subscriptions.RegisterAsync(receiverName, subscription?.Subjects);
            return Ok(stored);
        }
    }
}
