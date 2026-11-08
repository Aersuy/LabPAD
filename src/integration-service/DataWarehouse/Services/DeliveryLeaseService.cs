using DataWarehouse.Configuration;
using db_service.Interfaces;
using db_service.Models;
using http_contracts.Contracts;
using http_contracts.Mapping;
using shared.Logging;
using shared.Models;

namespace DataWarehouse.Services
{
    // Pull side of the delivery loop: the receiver asks for its due deliveries and the
    // warehouse leases them. Part 2 pushed deliveries on an open stream; over HTTP the
    // receiver polls instead, which is what makes the warehouse nodes interchangeable.
    public sealed class DeliveryLeaseService
    {
        private readonly IMessageService2 _messages;
        private readonly WarehouseSettings _settings;
        private readonly TimeProvider _clock;
        private readonly FileLogger _logger;

        public DeliveryLeaseService(
            IMessageService2 messages, WarehouseSettings settings, TimeProvider clock, FileLogger logger)
        {
            _messages = messages;
            _settings = settings;
            _clock = clock;
            _logger = logger;
        }

        public async Task<DeliveryBatchResource> LeaseAsync(Guid receiverId, int limit)
        {
            int batchSize = Math.Min(limit, _settings.MaxDeliveryBatch);
            List<DueDelivery> due = await _messages.GetDueDeliveriesAsync(
                _clock.GetUtcNow().UtcDateTime, new[] { receiverId }, batchSize);

            var leased = new List<DeliveryResource>(due.Count);
            foreach (DueDelivery delivery in due)
            {
                DeliveryResource? resource = await TryLeaseAsync(delivery);
                if (resource is not null)
                {
                    leased.Add(resource);
                }
            }
            return new DeliveryBatchResource { Items = leased };
        }

        // Returns null when the delivery must not be handed out: too many attempts,
        // the message is gone, it is unreadable, or another request leased it first.
        private async Task<DeliveryResource?> TryLeaseAsync(DueDelivery delivery)
        {
            if (delivery.Attempts >= _settings.MaxDeliveryAttempts)
            {
                await DeadLetterAsync(delivery, "Max attempts");
                return null;
            }
            MessageEnvelope? envelope = await _messages.LoadEnvelopeAsync(delivery.MessageId);
            if (envelope is null)
            {
                return null;
            }
            MessageResource message;
            try { message = MessageResourceMapper.ToResource(envelope); }
            catch (InvalidDataException ex)
            {
                await DeadLetterAsync(delivery, ex.Message);
                return null;
            }
            return await TakeLeaseAsync(delivery, message);
        }

        // RecordAttemptAsync is the atomic claim: it only succeeds for the request that
        // wins the race, so the same delivery is never leased twice at once.
        private async Task<DeliveryResource?> TakeLeaseAsync(DueDelivery delivery, MessageResource message)
        {
            DateTime now = _clock.GetUtcNow().UtcDateTime;
            int claimed = await _messages.RecordAttemptAsync(
                delivery.MessageId, delivery.ReceiverId, now, now + _settings.AckTimeout);
            if (claimed != 1)
            {
                return null;
            }
            _logger.Log("Warehouse", "Info",
                $"Leased {delivery.MessageId} to {delivery.ReceiverId} (attempt {delivery.Attempts + 1})");
            return new DeliveryResource { Message = message, Attempt = delivery.Attempts + 1 };
        }

        private async Task DeadLetterAsync(DueDelivery delivery, string reason)
        {
            await _messages.MarkDeadLetterAsync(delivery.MessageId, delivery.ReceiverId, reason);
            _logger.Log("Warehouse", "Warning",
                $"Delivery {delivery.MessageId} to {delivery.ReceiverId} dead lettered: {reason}");
        }
    }
}
