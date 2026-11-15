using DataWarehouse.Services;
using http_contracts.Contracts;
using http_contracts.Mapping;
using Microsoft.AspNetCore.Mvc;
using shared.Identity;

namespace DataWarehouse.Controllers
{
    // Delivery loop of one receiver: GET leases the due deliveries (pull based),
    // POST reports what happened with a leased delivery.
    [ApiController]
    [FormatFilter]
    [Produces("application/json", "application/xml")]
    [Route("subscriptions/{receiverName}/deliveries")]
    public sealed class DeliveriesController : ControllerBase
    {
        private readonly DeliveryLeaseService _leases;
        private readonly DeliveryStateService _state;

        public DeliveriesController(DeliveryLeaseService leases, DeliveryStateService state)
        {
            _leases = leases;
            _state = state;
        }

        // pullId (optional) makes the pull safe to repeat: the same id gets the same
        // leased deliveries back, without spending another attempt.
        [HttpGet]
        public async Task<ActionResult<DeliveryBatchResource>> Get(
            string receiverName, [FromQuery] int? limit, [FromQuery] string? pullId)
        {
            PageRequest page = PageRequest.Create(0, limit);
            Guid? pull = string.IsNullOrEmpty(pullId) ? null : MessageResourceMapper.ParseId(pullId, "pullId");
            return Ok(await _leases.LeaseAsync(ReceiverId(receiverName), page.Limit, pull));
        }

        [HttpPost("{messageId}/ack")]
        public async Task<ActionResult<AckResultResource>> Acknowledge(string receiverName, string messageId) =>
            Ok(await _state.AcknowledgeAsync(ReceiverId(receiverName), MessageId(messageId)));

        [HttpPost("{messageId}/nack")]
        public async Task<ActionResult<AckResultResource>> Reject(
            string receiverName, string messageId, [FromBody] NackResource? nack) =>
            Ok(await _state.RejectAsync(ReceiverId(receiverName), MessageId(messageId), nack));

        [HttpPost("{messageId}/extend")]
        public async Task<ActionResult<AckResultResource>> Extend(string receiverName, string messageId) =>
            Ok(await _state.ExtendAsync(ReceiverId(receiverName), MessageId(messageId)));

        // The name in the route is the receiver identity, the same derivation the
        // subscription used, so a receiver can only touch its own deliveries.
        private static Guid ReceiverId(string receiverName) => ReceiverIdentity.FromName(receiverName);

        private static Guid MessageId(string messageId) => MessageResourceMapper.ParseId(messageId, "messageId");
    }
}
