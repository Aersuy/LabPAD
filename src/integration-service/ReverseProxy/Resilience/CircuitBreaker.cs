namespace ReverseProxy.Resilience
{
    public enum CircuitState
    {
        // Requests pass through.
        Closed,
        // The upstream failed too often, requests are refused without being sent.
        Open,
        // The open period elapsed, exactly one trial request is allowed through.
        HalfOpen,
    }

    // Stops sending requests to an upstream that keeps failing, so a dead backend
    // costs a refusal instead of a timeout. One breaker per upstream.
    public sealed class CircuitBreaker
    {
        private readonly int _failureThreshold;
        private readonly TimeSpan _openDuration;
        private readonly TimeProvider _clock;
        private readonly Lock _lock = new();

        private CircuitState _state = CircuitState.Closed;
        private int _consecutiveFailures;
        private DateTimeOffset _openedAt;
        private bool _trialInFlight;

        public CircuitBreaker(int failureThreshold, TimeSpan openDuration, TimeProvider clock)
        {
            if (failureThreshold < 1)
            {
                throw new ArgumentOutOfRangeException(nameof(failureThreshold), failureThreshold, "At least one failure is required to open");
            }
            _failureThreshold = failureThreshold;
            _openDuration = openDuration;
            _clock = clock;
        }

        public CircuitState State
        {
            get
            {
                lock (_lock)
                {
                    return _state;
                }
            }
        }

        // False means the request must not be sent. Every true is paired with exactly
        // one RecordSuccess or RecordFailure, otherwise a half-open trial stays pending.
        public bool TryEnter()
        {
            lock (_lock)
            {
                PromoteWhenOpenPeriodElapsed();
                if (_state == CircuitState.Closed)
                {
                    return true;
                }
                if (_state == CircuitState.HalfOpen && !_trialInFlight)
                {
                    _trialInFlight = true;
                    return true;
                }
                return false;
            }
        }

        public void RecordSuccess()
        {
            lock (_lock)
            {
                _state = CircuitState.Closed;
                _consecutiveFailures = 0;
                _trialInFlight = false;
            }
        }

        public void RecordFailure()
        {
            lock (_lock)
            {
                _consecutiveFailures++;
                if (_state == CircuitState.HalfOpen || _consecutiveFailures >= _failureThreshold)
                {
                    Open();
                }
            }
        }

        private void PromoteWhenOpenPeriodElapsed()
        {
            if (_state == CircuitState.Open && _clock.GetUtcNow() - _openedAt >= _openDuration)
            {
                _state = CircuitState.HalfOpen;
                _trialInFlight = false;
            }
        }

        private void Open()
        {
            _state = CircuitState.Open;
            _openedAt = _clock.GetUtcNow();
            _trialInFlight = false;
        }
    }
}
