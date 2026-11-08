using http_contracts.Client;

namespace LoadTest
{
    // Runs the workers for the configured duration and aggregates what they measured.
    public sealed class LoadGenerator
    {
        private readonly WarehouseClient _warehouse;
        private readonly LoadSettings _settings;

        public LoadGenerator(WarehouseClient warehouse, LoadSettings settings)
        {
            _warehouse = warehouse;
            _settings = settings;
        }

        public async Task<LoadReportResult> RunAsync(CancellationToken ct)
        {
            using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
            stop.CancelAfter(_settings.Warmup + _settings.Duration);

            DateTimeOffset measureFrom = DateTimeOffset.UtcNow + _settings.Warmup;
            IReadOnlyList<LoadSample>[] perWorker = await Task.WhenAll(StartWorkers(measureFrom, stop.Token));

            return LoadReport.Build(perWorker.SelectMany(samples => samples).ToList(), _settings.Duration);
        }

        private IEnumerable<Task<IReadOnlyList<LoadSample>>> StartWorkers(
            DateTimeOffset measureFrom, CancellationToken ct) =>
            Enumerable
                .Range(0, _settings.Concurrency)
                .Select(index => new LoadWorker(_warehouse, _settings, index).RunAsync(measureFrom, ct));
    }
}
