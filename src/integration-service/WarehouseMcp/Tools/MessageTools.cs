using http_contracts.Client;
using http_contracts.Contracts;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using shared.Identity;
using System.ComponentModel;
using WarehouseMcp.Gateway;

namespace WarehouseMcp.Tools
{
    public sealed record UndeliveredMessage(
        string MessageId, IReadOnlyList<string> Subjects, DateTime TimeStamp, IReadOnlyList<DeliveryStatusResource> Deliveries);

    public sealed record UndeliveredReport(int Scanned, int WithProblems, IReadOnlyList<UndeliveredMessage> Messages);

    // The message system itself, through the proxy, exactly as a sender or a receiver
    // sees it: what was published, to whom it was delivered, and what is stuck.
    [McpServerToolType]
    public sealed class MessageTools
    {
        // Messages published from Claude carry a stable sender id, so they can be told
        // apart from those of the sender clients.
        public static readonly Guid SenderId = ReceiverIdentity.FromName("claude-mcp");

        private readonly IWarehouseGateway _gateway;

        public MessageTools(IWarehouseGateway gateway)
        {
            _gateway = gateway;
        }

        [McpServerTool(Name = "list_messages", ReadOnly = true, Idempotent = true)]
        [Description("Lists stored messages, newest first, optionally only those of one subject. Paged.")]
        public Task<MessagePageResource> ListMessagesAsync(
            [Description("Only messages of this subject (optional)")] string? subject = null,
            [Description("How many to skip")] int offset = 0,
            [Description("Page size, 1-100")] int limit = 10,
            CancellationToken ct = default) =>
            ToolErrors.Guard(() => _gateway.GetMessagesAsync(subject, Math.Max(0, offset), Math.Clamp(limit, 1, 100), ct));

        [McpServerTool(Name = "get_message", ReadOnly = true, Idempotent = true)]
        [Description("One message by id, with its subjects and content.")]
        public async Task<object> GetMessageAsync([Description("Message id (GUID)")] string messageId, CancellationToken ct = default)
        {
            MessageResource? message = await ToolErrors.Guard(() => _gateway.GetMessageAsync(ParseId(messageId), ct));
            return message is null ? new { found = false, messageId } : message;
        }

        [McpServerTool(Name = "get_message_deliveries", ReadOnly = true, Idempotent = true)]
        [Description("What happened to a message: one line per subscribed receiver with its delivery state " +
                     "(Pending, Acked, DeadLettered), attempts, next attempt time and last error.")]
        public Task<DeliveryStatusListResource> GetMessageDeliveriesAsync(
            [Description("Message id (GUID)")] string messageId, CancellationToken ct = default) =>
            ToolErrors.Guard(() => _gateway.GetDeliveriesAsync(ParseId(messageId), ct));

        [McpServerTool(Name = "find_undelivered_messages", ReadOnly = true, Idempotent = true)]
        [Description("Scans the most recent messages and returns those that are not yet acknowledged by every " +
                     "receiver: still pending (with retries) or dead-lettered, with the last error. Use it to find " +
                     "stuck receivers or poison messages.")]
        public Task<UndeliveredReport> FindUndeliveredMessagesAsync(
            [Description("Only messages of this subject (optional)")] string? subject = null,
            [Description("How many recent messages to scan, 1-200")] int scan = 50,
            CancellationToken ct = default) =>
            ToolErrors.Guard(() => ScanAsync(subject, scan, ct));

        private async Task<UndeliveredReport> ScanAsync(string? subject, int scan, CancellationToken ct)
        {
            int toScan = Math.Clamp(scan, 1, 200);
            var found = new List<UndeliveredMessage>();
            int scanned = 0;
            for (int offset = 0; scanned < toScan; offset += 100)
            {
                MessagePageResource page = await _gateway.GetMessagesAsync(subject, offset, Math.Min(100, toScan - scanned), ct);
                foreach (MessageResource message in page.Items)
                {
                    DeliveryStatusListResource deliveries = await _gateway.GetDeliveriesAsync(Guid.Parse(message.MessageId), ct);
                    List<DeliveryStatusResource> open = deliveries.Items
                        .Where(d => !string.Equals(d.Status, "Acked", StringComparison.OrdinalIgnoreCase))
                        .ToList();
                    if (open.Count > 0)
                    {
                        found.Add(new UndeliveredMessage(message.MessageId, message.Subjects, message.TimeStamp, open));
                    }
                }
                scanned += page.Items.Count;
                if (page.Items.Count == 0 || offset + page.Items.Count >= page.Total)
                {
                    break;
                }
            }
            return new UndeliveredReport(scanned, found.Count, found);
        }

        [McpServerTool(Name = "publish_message", Destructive = false, Idempotent = false)]
        [Description("Publishes a new message on one or more subjects, as a sender would. Every receiver subscribed " +
                     "to one of the subjects gets a delivery. Returns the message id and how many receivers it targets.")]
        public Task<StoreResultResource> PublishMessageAsync(
            [Description("Subjects, e.g. [\"orders\"]")] string[] subjects,
            [Description("Message content (text)")] string content,
            CancellationToken ct = default)
        {
            List<string> cleaned = (subjects ?? []).Select(s => s.Trim()).Where(s => s.Length > 0).Distinct().ToList();
            if (cleaned.Count == 0)
            {
                throw new McpException("At least one subject is required");
            }
            var message = new MessageResource
            {
                MessageId = Guid.CreateVersion7().ToString(),
                SenderId = SenderId.ToString(),
                TimeStamp = DateTime.UtcNow,
                Version = 1,
                Subjects = cleaned,
                Content = content ?? string.Empty,
            };
            return ToolErrors.Guard(() => _gateway.PutMessageAsync(message, ct));
        }

        private static Guid ParseId(string messageId)
        {
            if (!Guid.TryParse(messageId, out Guid id))
            {
                throw new McpException($"'{messageId}' is not a message id (GUID)");
            }
            return id;
        }
    }
}
