using http_contracts.Client;
using http_contracts.Contracts;
using http_contracts.Mapping;
using receivers.Implementation;
using receivers.Interfaces;
using shared.Logging;
using shared.Models;

namespace receiversHttp
{
    // Runs one leased delivery through its handler and reports the outcome. The
    // delivery guarantee is at least once, so the effect store is what makes the
    // visible effect happen exactly once.
    public sealed class DeliveryProcessor
    {
        private readonly WarehouseClient _warehouse;
        private readonly ReceiverSettings _settings;
        private readonly IEffectStore _effects;
        private readonly IReadOnlyDictionary<int, IDataHandler> _handlers;
        private readonly FileLogger _logger;

        public DeliveryProcessor(
            WarehouseClient warehouse,
            ReceiverSettings settings,
            IEffectStore effects,
            IReadOnlyDictionary<int, IDataHandler> handlers,
            FileLogger logger)
        {
            _warehouse = warehouse;
            _settings = settings;
            _effects = effects;
            _handlers = handlers;
            _logger = logger;
        }

        public async Task ProcessAsync(DeliveryResource delivery, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(delivery);
            MessageEnvelope envelope;
            try
            {
                envelope = MessageResourceMapper.ToEnvelope(delivery.Message, ParseId(delivery));
            }
            catch (InvalidDataException ex)
            {
                _logger.Log("Receiver", "Warning", $"Invalid delivery: {ex.Message}");
                await RejectAsync(delivery, ex.Message, retryable: false, ct);
                return;
            }
            await HandleAsync(envelope, delivery, ct);
        }

        private async Task HandleAsync(MessageEnvelope envelope, DeliveryResource delivery, CancellationToken ct)
        {
            if (!_handlers.TryGetValue(envelope.Version, out IDataHandler? handler))
            {
                await RejectAsync(delivery, $"No handler for version {envelope.Version}", retryable: false, ct);
                return;
            }
            try
            {
                ApplyOnce(envelope, await RunWithLeaseAsync(handler, envelope, ct));
            }
            catch (PermanentFailureException ex)
            {
                await RejectAsync(delivery, ex.Message, retryable: false, ct);
                return;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                await RejectAsync(delivery, ex.Message, retryable: true, ct);
                return;
            }
            await AcknowledgeAsync(envelope.MessageId, ct);
        }

        private void ApplyOnce(MessageEnvelope envelope, string content)
        {
            if (_effects.ApplyOnce(envelope.MessageId, content))
            {
                _logger.Log("Receiver", "Info",
                    $"[{envelope.TimeStamp:HH:mm:ss}] (v{envelope.Version}) applied {envelope.MessageId}: {content}");
            }
        }

        // The handler may take longer than the lease, so the lease is pushed back while
        // it runs instead of letting the warehouse hand the message to someone else.
        private async Task<string> RunWithLeaseAsync(IDataHandler handler, MessageEnvelope envelope, CancellationToken ct)
        {
            using var finished = CancellationTokenSource.CreateLinkedTokenSource(ct);
            Task extending = ExtendLeaseLoopAsync(envelope.MessageId, finished.Token);
            try
            {
                return await Task.Run(() => handler.Handle(envelope), ct);
            }
            finally
            {
                await finished.CancelAsync();
                await extending;
            }
        }

        private async Task ExtendLeaseLoopAsync(Guid messageId, CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(_settings.LeaseExtendInterval, ct);
                    await _warehouse.ExtendAsync(_settings.Name, messageId, ct);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (Exception ex) when (ex is WarehouseRequestException or HttpRequestException)
                {
                    // The warehouse leases the message again, the effect store stops the duplicate.
                    _logger.Log("Receiver", "Warning", $"Extend for {messageId} failed: {ex.Message}");
                }
            }
        }

        // A lost ack costs a redelivery, never a lost message, so a failed ack is a
        // warning and not an error.
        private async Task AcknowledgeAsync(Guid messageId, CancellationToken ct)
        {
            try
            {
                await _warehouse.AcknowledgeAsync(_settings.Name, messageId, ct);
            }
            catch (Exception ex) when (ex is WarehouseRequestException or HttpRequestException or TaskCanceledException)
            {
                _logger.Log("Receiver", "Warning", $"Ack for {messageId} failed: {ex.Message}");
            }
        }

        private async Task RejectAsync(DeliveryResource delivery, string reason, bool retryable, CancellationToken ct)
        {
            if (!Guid.TryParse(delivery.Message.MessageId, out Guid messageId))
            {
                return;
            }
            try
            {
                await _warehouse.RejectAsync(
                    _settings.Name, messageId, new NackResource { Reason = reason, Retryable = retryable }, ct);
            }
            catch (Exception ex) when (ex is WarehouseRequestException or HttpRequestException or TaskCanceledException)
            {
                _logger.Log("Receiver", "Warning", $"Nack for {messageId} failed: {ex.Message}");
            }
        }

        private static Guid ParseId(DeliveryResource delivery) =>
            MessageResourceMapper.ParseId(delivery.Message?.MessageId, "MessageId");
    }
}
