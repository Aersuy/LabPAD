using DataWarehouse.Configuration;
using db_service.Interfaces;
using http_contracts.Contracts;
using shared.Logging;

namespace DataWarehouse.Services
{
    // State changes a receiver POSTs back for a leased delivery.
    // All three are idempotent: Recorded = false means the delivery had already
    // left the pending state, which is the normal answer to a replayed call.
    public sealed class DeliveryStateService
    {
        private readonly IMessageService2 _messages;
        private readonly WarehouseSettings _settings;
        private readonly TimeProvider _clock;
        private readonly FileLogger _logger;

        public DeliveryStateService(
            IMessageService2 messages, WarehouseSettings settings, TimeProvider clock, FileLogger logger)
        {
            _messages = messages;
            _settings = settings;
            _clock = clock;
            _logger = logger;
        }

        public async Task<AckResultResource> AcknowledgeAsync(Guid receiverId, Guid messageId)
        {
            _logger.Log("Warehouse", "Info", $"Receiver {receiverId} ACKed {messageId}");
            int updated = await _messages.MarkAckedAsync(messageId, receiverId);
            return new AckResultResource { Recorded = updated > 0 };
        }

        public async Task<AckResultResource> RejectAsync(Guid receiverId, Guid messageId, NackResource? nack)
        {
            string reason = nack?.Reason ?? string.Empty;
            bool retryable = nack?.Retryable ?? false;
            _logger.Log("Warehouse", "Warning",
                $"Receiver {receiverId} NACKed {messageId} with reason: {reason}, retryable: {retryable}");

            int updated = retryable
                ? await _messages.MarkRetryLaterAsync(messageId, receiverId, reason, NextRetryAt())
                : await _messages.MarkDeadLetterAsync(messageId, receiverId, reason);
            return new AckResultResource { Recorded = updated > 0 };
        }

        // Pushes the lease back without spending an attempt: a slow consumer must not
        // burn its retries and end up in the dead letter state.
        public async Task<AckResultResource> ExtendAsync(Guid receiverId, Guid messageId)
        {
            int updated = await _messages.ExtendLeaseAsync(messageId, receiverId, LeaseExpiry());
            return new AckResultResource { Recorded = updated > 0 };
        }

        private DateTime NextRetryAt() => _clock.GetUtcNow().UtcDateTime + _settings.RetryDelay;

        private DateTime LeaseExpiry() => _clock.GetUtcNow().UtcDateTime + _settings.AckTimeout;
    }
}
