using http_contracts.Client;
using http_contracts.Contracts;
using shared.Logging;

namespace receiversHttp
{
    // Part 3 receiver. Part 2 was pushed deliveries on an open stream; here the
    // receiver pulls: it registers its durable subscription once, then asks the proxy
    // for the deliveries that are due and reports back what it did with each one.
    public sealed class HttpReceiver
    {
        private readonly WarehouseClient _warehouse;
        private readonly ReceiverSettings _settings;
        private readonly DeliveryProcessor _processor;
        private readonly FileLogger _logger;

        // Kept until a pull gets a reply. If the reply is lost, the next pull repeats
        // this id and the warehouse hands back the deliveries it leased, instead of
        // leaving them leased to nobody until the lease expires.
        private Guid _pullId = Guid.CreateVersion7();

        public HttpReceiver(
            WarehouseClient warehouse, ReceiverSettings settings, DeliveryProcessor processor, FileLogger logger)
        {
            _warehouse = warehouse;
            _settings = settings;
            _processor = processor;
            _logger = logger;
        }

        public async Task RunAsync(CancellationToken ct)
        {
            _logger.Log("Receiver", "Info", $"Receiver {_settings.Name} ({_settings.ReceiverId})");
            while (!ct.IsCancellationRequested)
            {
                if (await SubscribeAsync(ct))
                {
                    await PollLoopAsync(ct);
                }
                await Task.Delay(_settings.ErrorPollInterval, ct);
            }
        }

        // The subscription is durable, so it only has to be stored once; it is retried
        // after an outage because a restarted warehouse may be reachable again.
        private async Task<bool> SubscribeAsync(CancellationToken ct)
        {
            try
            {
                SubscriptionResource stored = await _warehouse.PutSubscriptionAsync(
                    _settings.Name, _settings.Subjects, ct);
                _logger.Log("Receiver", "Info", $"Subscribed to: {string.Join(", ", stored.Subjects)}");
                return true;
            }
            catch (WarehouseRequestException ex) when (!ex.IsRetryable)
            {
                _logger.Log("Receiver", "Error", $"Subscription rejected: {ex.Detail}");
                return false;
            }
            catch (Exception ex) when (ex is WarehouseRequestException or HttpRequestException or TaskCanceledException)
            {
                _logger.Log("Receiver", "Warning", $"Could not subscribe: {ex.Message}");
                return false;
            }
        }

        // Leaves the loop on a transport failure so the subscription is established
        // again against whichever warehouse node the proxy picks next.
        private async Task PollLoopAsync(CancellationToken ct)
        {
            _logger.Log("Receiver", "Info", "Waiting for messages");
            while (!ct.IsCancellationRequested)
            {
                DeliveryBatchResource? batch = await PullAsync(ct);
                if (batch is null)
                {
                    return;
                }
                foreach (DeliveryResource delivery in batch.Items)
                {
                    await _processor.ProcessAsync(delivery, ct);
                }
                if (batch.Items.Count == 0)
                {
                    await Task.Delay(_settings.IdlePollInterval, ct);
                }
            }
        }

        private async Task<DeliveryBatchResource?> PullAsync(CancellationToken ct)
        {
            try
            {
                DeliveryBatchResource batch = await _warehouse.PullDeliveriesAsync(
                    _settings.Name, _settings.BatchSize, _pullId, ct);
                _pullId = Guid.CreateVersion7();
                return batch;
            }
            catch (Exception ex) when (ex is WarehouseRequestException or HttpRequestException or TaskCanceledException)
            {
                _logger.Log("Receiver", "Warning", $"Pull failed: {ex.Message}");
                return null;
            }
        }
    }
}
