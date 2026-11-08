namespace ReverseProxy.Resilience
{
    // Exponential backoff with equal jitter. Deterministic: the random sample is drawn
    // by the caller and passed in, so the delay of a given attempt is reproducible.
    // Jitter spreads the retries of concurrent clients instead of letting them all
    // hit the recovering upstream at the same instant.
    public sealed class BackoffCalculator
    {
        private readonly TimeSpan _baseDelay;
        private readonly TimeSpan _maxDelay;
        private readonly double _jitterFraction;

        public BackoffCalculator(TimeSpan baseDelay, TimeSpan maxDelay, double jitterFraction)
        {
            if (baseDelay <= TimeSpan.Zero)
            {
                throw new ArgumentOutOfRangeException(nameof(baseDelay), baseDelay, "Base delay must be positive");
            }
            if (maxDelay < baseDelay)
            {
                throw new ArgumentOutOfRangeException(nameof(maxDelay), maxDelay, "Max delay must not be below the base delay");
            }
            if (jitterFraction < 0 || jitterFraction > 1)
            {
                throw new ArgumentOutOfRangeException(nameof(jitterFraction), jitterFraction, "Jitter fraction must be in [0, 1]");
            }
            _baseDelay = baseDelay;
            _maxDelay = maxDelay;
            _jitterFraction = jitterFraction;
        }

        // attempt is 1 based. jitterSample is a uniform value in [0, 1).
        // The result lies in [exponential * (1 - fraction), exponential].
        public TimeSpan Delay(int attempt, double jitterSample)
        {
            if (attempt < 1)
            {
                throw new ArgumentOutOfRangeException(nameof(attempt), attempt, "Attempts are counted from one");
            }
            if (jitterSample < 0 || jitterSample >= 1)
            {
                throw new ArgumentOutOfRangeException(nameof(jitterSample), jitterSample, "Sample must be in [0, 1)");
            }
            double exponential = Exponential(attempt);
            double floor = exponential * (1 - _jitterFraction);
            return TimeSpan.FromMilliseconds(floor + (exponential - floor) * jitterSample);
        }

        private double Exponential(int attempt)
        {
            double doublings = Math.Pow(2, attempt - 1);
            return Math.Min(_baseDelay.TotalMilliseconds * doublings, _maxDelay.TotalMilliseconds);
        }
    }
}
