using http_contracts.Client;
using http_contracts.Contracts;
using shared.Logging;

namespace providersHttp
{
    // Part 3 storage node. It PUTs its messages to the proxy, which forwards them to
    // one of the warehouse nodes. PUT keyed by the message id makes a resend
    // idempotent, so a lost reply costs a duplicate report and nothing else.
    public sealed class HttpSender
    {
        private const int MaxAttempts = 5;

        private readonly WarehouseClient _warehouse;
        private readonly SenderConsole _console;
        private readonly TimeSpan _retryDelay;
        private readonly FileLogger _logger;
        private readonly Guid _id = Guid.CreateVersion7();

        public HttpSender(WarehouseClient warehouse, SenderConsole console, TimeSpan retryDelay, FileLogger logger)
        {
            _warehouse = warehouse;
            _console = console;
            _retryDelay = retryDelay;
            _logger = logger;
        }

        public async Task RunAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                MessageResource message = BuildMessage(_console.ReadSubjects(), _console.ReadContent());
                StoreResultResource? stored = await PublishAsync(message, ct);
                if (stored is not null)
                {
                    await ReportDeliveriesAsync(stored.MessageId, ct);
                }
                if (!_console.AskAnother())
                {
                    return;
                }
            }
        }

        private MessageResource BuildMessage(List<string> subjects, string content) => new()
        {
            MessageId = Guid.CreateVersion7().ToString(),
            SenderId = _id.ToString(),
            TimeStamp = DateTime.UtcNow,
            Version = 1,
            Subjects = subjects,
            Content = content,
        };

        // Null means the message was not accepted. A retryable failure is resent with
        // the same id; a rejection is final, resending it would fail the same way.
        private async Task<StoreResultResource?> PublishAsync(MessageResource message, CancellationToken ct)
        {
            for (int attempt = 1; attempt <= MaxAttempts; attempt++)
            {
                try
                {
                    return LogStored(await _warehouse.PutMessageAsync(message, ct), attempt);
                }
                catch (WarehouseRequestException ex) when (!ex.IsRetryable)
                {
                    _logger.Log("Sender", "Error", $"Warehouse rejected {message.MessageId}: {ex.Detail}");
                    return null;
                }
                catch (Exception ex) when (ex is WarehouseRequestException or HttpRequestException or TaskCanceledException)
                {
                    _logger.Log("Sender", "Warning", $"Send of {message.MessageId} failed (attempt {attempt}): {ex.Message}");
                    await Task.Delay(_retryDelay, ct);
                }
            }
            _logger.Log("Sender", "Error", $"Giving up on {message.MessageId} after {MaxAttempts} attempts");
            return null;
        }

        private StoreResultResource LogStored(StoreResultResource stored, int attempt)
        {
            _logger.Log("Sender", "Info",
                $"Message {stored.MessageId} stored (attempt {attempt}, {(stored.Duplicate ? "duplicate" : "new")}, {stored.TargetReceivers} target receiver(s))");
            if (stored.TargetReceivers == 0)
            {
                _logger.Log("Sender", "Warning", $"Message {stored.MessageId} has no subscriber, it will not be delivered");
            }
            return stored;
        }

        // The pull side of the POST/GET pair: the source node asks the warehouse what
        // happened to the message it sent.
        private async Task ReportDeliveriesAsync(string messageId, CancellationToken ct)
        {
            if (!_console.AskDeliveryStatus())
            {
                return;
            }
            try
            {
                DeliveryStatusListResource statuses = await _warehouse.GetDeliveryStatusesAsync(Guid.Parse(messageId), ct);
                _console.WriteStatuses(statuses);
            }
            catch (Exception ex) when (ex is WarehouseRequestException or HttpRequestException or TaskCanceledException)
            {
                _logger.Log("Sender", "Warning", $"Could not read the delivery state of {messageId}: {ex.Message}");
            }
        }
    }
}
