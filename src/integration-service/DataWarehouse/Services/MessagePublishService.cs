using DataWarehouse.Infrastructure;
using db_service.Interfaces;
using http_contracts.Contracts;
using shared.Logging;
using shared.Models;

namespace DataWarehouse.Services
{
    // Write path of the warehouse: a storage node PUTs a message, the warehouse
    // resolves the durable subscriptions and stores one delivery per subscriber.
    // Storing is idempotent on the message id, so a resent PUT is reported as a duplicate.
    public sealed class MessagePublishService
    {
        private readonly IMessageService2 _messages;
        private readonly FileLogger _logger;

        public MessagePublishService(IMessageService2 messages, FileLogger logger)
        {
            _messages = messages;
            _logger = logger;
        }

        public async Task<StoreResultResource> StoreAsync(MessageEnvelope envelope)
        {
            ArgumentNullException.ThrowIfNull(envelope);
            IReadOnlyCollection<Guid> targets = await ResolveSubscribersAsync(envelope);
            bool isNew = await StoreIfNewAsync(envelope, targets);

            _logger.Log("Warehouse", "Info",
                $"Message {envelope.MessageId}: {(isNew ? "stored" : "duplicate")}, {targets.Count} target receiver(s)");
            WarnWhenNobodyListens(envelope, isNew, targets.Count);

            return new StoreResultResource
            {
                MessageId = envelope.MessageId.ToString(),
                Duplicate = !isNew,
                TargetReceivers = targets.Count,
            };
        }

        private async Task<IReadOnlyCollection<Guid>> ResolveSubscribersAsync(MessageEnvelope envelope)
        {
            try
            {
                return await _messages.GetSubscriberIdsForSubjectsAsync(envelope.Subject);
            }
            catch (Exception ex)
            {
                throw new WarehouseStorageException("Could not read the subscriptions", ex);
            }
        }

        private async Task<bool> StoreIfNewAsync(MessageEnvelope envelope, IReadOnlyCollection<Guid> targets)
        {
            try
            {
                return await _messages.StoreMessageIfNewAsync(envelope, targets);
            }
            catch (Exception ex)
            {
                throw new WarehouseStorageException($"Could not store message {envelope.MessageId}", ex);
            }
        }

        // A new message nobody subscribed to is accepted but will never be delivered,
        // which is almost always a misconfigured subject.
        private void WarnWhenNobodyListens(MessageEnvelope envelope, bool isNew, int targetCount)
        {
            if (isNew && targetCount == 0)
            {
                _logger.Log("Warehouse", "Warning",
                    $"Message {envelope.MessageId} has no subscriber for subjects: {string.Join(", ", envelope.Subject)}");
            }
        }
    }
}
