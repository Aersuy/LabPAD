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

        public Task<DeliveryBatchResource> LeaseAsync(Guid receiverId, int limit) =>
            LeaseAsync(receiverId, limit, null);

        // pullId makes the pull idempotent. The deliveries a previous pull with the same
        // id leased, and whose lease is still running, are handed out again first,
        // without spending another attempt; only the remaining room is filled with new
        // leases. So when the reply of a pull is lost (proxy timeout, retry on another
        // node, receiver gone), repeating the pull with the same id gets the deliveries
        // instead of leaving them leased to nobody until the lease expires.
        public async Task<DeliveryBatchResource> LeaseAsync(Guid receiverId, int limit, Guid? pullId)
        {
            int batchSize = Math.Min(limit, _settings.MaxDeliveryBatch);
            DateTime now = _clock.GetUtcNow().UtcDateTime;
            var leased = new List<DeliveryResource>(batchSize);

            if (pullId is Guid previousPull)
            {
                List<DueDelivery> held = await _messages.GetLeasedDeliveriesAsync(receiverId, previousPull, now, batchSize);
                foreach (DueDelivery delivery in held)
                {
                    DeliveryResource? resource = await ServeAgainAsync(delivery);
                    if (resource is not null)
                    {
                        leased.Add(resource);
                    }
                }
            }

            int room = batchSize - leased.Count;
            if (room <= 0)
            {
                return new DeliveryBatchResource { Items = leased };
            }
            List<DueDelivery> due = await _messages.GetDueDeliveriesAsync(now, new[] { receiverId }, room);
            foreach (DueDelivery delivery in due)
            {
                DeliveryResource? resource = await TryLeaseAsync(delivery, pullId);
                if (resource is not null)
                {
                    leased.Add(resource);
                }
            }
            return new DeliveryBatchResource { Items = leased };
        }

        // A delivery this pull already leased: same attempt number, nothing is claimed.
        private async Task<DeliveryResource?> ServeAgainAsync(DueDelivery delivery)
        {
            MessageEnvelope? envelope = await _messages.LoadEnvelopeAsync(delivery.MessageId);
            if (envelope is null)
            {
                return null;
            }
            MessageResource message;
            try { message = MessageResourceMapper.ToResource(envelope); }
            catch (InvalidDataException)
            {
                return null;
            }
            _logger.Log("Warehouse", "Info",
                $"Re-served {delivery.MessageId} to {delivery.ReceiverId} (attempt {delivery.Attempts}, repeated pull)");
            return new DeliveryResource { Message = message, Attempt = delivery.Attempts };
        }

        // Returns null when the delivery must not be handed out: too many attempts,
        // the message is gone, it is unreadable, or another request leased it first.
        private async Task<DeliveryResource?> TryLeaseAsync(DueDelivery delivery, Guid? pullId)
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
            return await TakeLeaseAsync(delivery, message, pullId);
        }

        // RecordAttemptAsync is the atomic claim: it only succeeds for the request that
        // wins the race, so the same delivery is never leased twice at once.
        private async Task<DeliveryResource?> TakeLeaseAsync(DueDelivery delivery, MessageResource message, Guid? pullId)
        {
            DateTime now = _clock.GetUtcNow().UtcDateTime;
            int claimed = pullId is Guid leaseId
                ? await _messages.ClaimLeaseAsync(
                    delivery.MessageId, delivery.ReceiverId, now, now + _settings.AckTimeout, leaseId)
                : await _messages.RecordAttemptAsync(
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
