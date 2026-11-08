using DataWarehouse.Infrastructure;
using db_service.Interfaces;
using http_contracts.Contracts;
using shared.Identity;
using shared.Logging;

namespace DataWarehouse.Services
{
    // Durable subscriptions. The receiver id is derived from the receiver name, so the
    // same name always owns the same deliveries, across restarts and across warehouse nodes.
    public sealed class SubscriptionService
    {
        private readonly IMessageService2 _messages;
        private readonly FileLogger _logger;

        public SubscriptionService(IMessageService2 messages, FileLogger logger)
        {
            _messages = messages;
            _logger = logger;
        }

        public async Task<SubscriptionResource> RegisterAsync(string? receiverName, IReadOnlyList<string>? subjects)
        {
            string name = ReceiverIdentity.NormalizeName(receiverName);
            List<string> cleaned = CleanSubjects(subjects);
            Guid receiverId = ReceiverIdentity.FromName(name);

            await UpsertAsync(receiverId, name, cleaned);
            _logger.Log("Warehouse", "Info", $"Receiver {name} ({receiverId}) subscribed to: {string.Join(", ", cleaned)}");

            return new SubscriptionResource
            {
                ReceiverName = name,
                ReceiverId = receiverId.ToString(),
                Subjects = cleaned,
            };
        }

        private async Task UpsertAsync(Guid receiverId, string name, List<string> subjects)
        {
            try
            {
                await _messages.UpsertSubscriptionAsync(receiverId, name, subjects);
            }
            catch (Exception ex)
            {
                throw new WarehouseStorageException($"Could not store the subscription of {name}", ex);
            }
        }

        private static List<string> CleanSubjects(IReadOnlyList<string>? subjects)
        {
            List<string> cleaned = (subjects ?? Array.Empty<string>())
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Select(s => s.Trim())
                .Distinct()
                .ToList();
            if (cleaned.Count == 0)
            {
                throw new InvalidDataException("At least one subject is required");
            }
            return cleaned;
        }
    }
}
