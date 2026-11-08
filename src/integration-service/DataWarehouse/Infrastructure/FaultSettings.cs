namespace DataWarehouse.Infrastructure
{
    // Injected degradation of this warehouse node, used to reproduce the critical
    // scenario of the lab: a backend that becomes slow or unavailable under load.
    public sealed record FaultSettings(TimeSpan Latency, double FailurePercent)
    {
        public static FaultSettings None { get; } = new(TimeSpan.Zero, 0);

        public static FaultSettings Create(int latencyMs, double failurePercent)
        {
            if (latencyMs < 0)
            {
                throw new InvalidDataException("latencyMs must be zero or greater");
            }
            if (failurePercent < 0 || failurePercent > 100)
            {
                throw new InvalidDataException("failurePercent must be between 0 and 100");
            }
            return new FaultSettings(TimeSpan.FromMilliseconds(latencyMs), failurePercent);
        }

        // sample is a uniform value in [0, 1) drawn by the caller, so the decision itself
        // stays deterministic and testable.
        public bool ShouldFail(double sample) => sample * 100 < FailurePercent;

        public bool IsActive => Latency > TimeSpan.Zero || FailurePercent > 0;
    }
}
