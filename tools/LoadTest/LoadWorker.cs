using http_contracts.Client;
using http_contracts.Contracts;
using System.Diagnostics;

namespace LoadTest
{
    // One simulated client. Each worker owns its samples and its random source, so the
    // workers never share mutable state and need no locking.
    public sealed class LoadWorker
    {
        private readonly WarehouseClient _warehouse;
        private readonly LoadSettings _settings;
        private readonly Random _random;
        private readonly List<LoadSample> _samples = new();

        public LoadWorker(WarehouseClient warehouse, LoadSettings settings, int workerIndex)
        {
            _warehouse = warehouse;
            _settings = settings;
            _random = new Random(settings.Seed + workerIndex);
        }

        // measureFrom is when the warmup ends: earlier samples are dropped. The request
        // that the end of the run cut short is dropped too, otherwise every worker
        // would report one failure that the system never caused.
        public async Task<IReadOnlyList<LoadSample>> RunAsync(DateTimeOffset measureFrom, CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                LoadOperation operation = NextOperation();
                LoadSample sample = await MeasureAsync(operation, ct);
                if (ct.IsCancellationRequested)
                {
                    break;
                }
                if (DateTimeOffset.UtcNow >= measureFrom)
                {
                    _samples.Add(sample);
                }
            }
            return _samples;
        }

        private LoadOperation NextOperation() =>
            _random.Next(100) < _settings.ReadPercent ? LoadOperation.ReadPage : LoadOperation.WriteMessage;

        private async Task<LoadSample> MeasureAsync(LoadOperation operation, CancellationToken ct)
        {
            long startedAt = Stopwatch.GetTimestamp();
            try
            {
                await ExecuteAsync(operation, ct);
                return new LoadSample(operation, true, 200, Elapsed(startedAt));
            }
            catch (WarehouseRequestException ex)
            {
                return new LoadSample(operation, false, ex.StatusCode, Elapsed(startedAt));
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidDataException)
            {
                return new LoadSample(operation, false, 0, Elapsed(startedAt));
            }
        }

        private Task ExecuteAsync(LoadOperation operation, CancellationToken ct) => operation switch
        {
            LoadOperation.ReadPage => _warehouse.GetMessagesAsync(_settings.Subject, 0, _settings.PageLimit, ct),
            LoadOperation.WriteMessage => _warehouse.PutMessageAsync(NewMessage(), ct),
            _ => throw new ArgumentOutOfRangeException(nameof(operation), operation, "Unknown operation"),
        };

        private MessageResource NewMessage() => new()
        {
            MessageId = Guid.CreateVersion7().ToString(),
            SenderId = Guid.CreateVersion7().ToString(),
            TimeStamp = DateTime.UtcNow,
            Version = 1,
            Subjects = [_settings.Subject],
            Content = $"load {_random.Next():x8}",
        };

        private static double Elapsed(long startedAt) =>
            Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds;
    }
}
