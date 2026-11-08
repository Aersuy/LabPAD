using ReverseProxy.Resilience;

namespace UnitTests.Http
{
    public class CircuitBreakerTests
    {
        private static readonly TimeSpan OpenFor = TimeSpan.FromSeconds(5);

        private static CircuitBreaker Build(ManualTimeProvider clock, int threshold = 3) =>
            new(threshold, OpenFor, clock);

        [Fact]
        public void NewBreaker_IsClosedAndLetsRequestsThrough()
        {
            CircuitBreaker breaker = Build(ManualTimeProvider.AtEpoch());

            Assert.Equal(CircuitState.Closed, breaker.State);
            Assert.True(breaker.TryEnter());
        }

        [Fact]
        public void FailuresBelowTheThreshold_KeepItClosed()
        {
            CircuitBreaker breaker = Build(ManualTimeProvider.AtEpoch());

            breaker.RecordFailure();
            breaker.RecordFailure();

            Assert.Equal(CircuitState.Closed, breaker.State);
        }

        [Fact]
        public void ReachingTheThreshold_OpensItAndRefusesRequests()
        {
            CircuitBreaker breaker = Build(ManualTimeProvider.AtEpoch());

            Fail(breaker, 3);

            Assert.Equal(CircuitState.Open, breaker.State);
            Assert.False(breaker.TryEnter());
        }

        [Fact]
        public void ASuccessBetweenFailures_ResetsTheCount()
        {
            CircuitBreaker breaker = Build(ManualTimeProvider.AtEpoch());

            breaker.RecordFailure();
            breaker.RecordFailure();
            breaker.RecordSuccess();
            breaker.RecordFailure();

            Assert.Equal(CircuitState.Closed, breaker.State);
        }

        [Fact]
        public void AfterTheOpenPeriod_ExactlyOneTrialIsAllowed()
        {
            ManualTimeProvider clock = ManualTimeProvider.AtEpoch();
            CircuitBreaker breaker = Build(clock);
            Fail(breaker, 3);

            clock.Advance(OpenFor);

            Assert.True(breaker.TryEnter());
            Assert.False(breaker.TryEnter());
            Assert.Equal(CircuitState.HalfOpen, breaker.State);
        }

        [Fact]
        public void ASuccessfulTrial_ClosesTheBreaker()
        {
            ManualTimeProvider clock = ManualTimeProvider.AtEpoch();
            CircuitBreaker breaker = Build(clock);
            Fail(breaker, 3);
            clock.Advance(OpenFor);
            breaker.TryEnter();

            breaker.RecordSuccess();

            Assert.Equal(CircuitState.Closed, breaker.State);
            Assert.True(breaker.TryEnter());
        }

        // One failed trial is enough to reopen: the upstream is still broken.
        [Fact]
        public void AFailedTrial_ReopensTheBreakerForAnotherPeriod()
        {
            ManualTimeProvider clock = ManualTimeProvider.AtEpoch();
            CircuitBreaker breaker = Build(clock);
            Fail(breaker, 3);
            clock.Advance(OpenFor);
            breaker.TryEnter();

            breaker.RecordFailure();

            Assert.Equal(CircuitState.Open, breaker.State);
            Assert.False(breaker.TryEnter());
        }

        [Fact]
        public void AThresholdBelowOne_IsRejected()
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => new CircuitBreaker(0, OpenFor, TimeProvider.System));
        }

        private static void Fail(CircuitBreaker breaker, int times)
        {
            for (int i = 0; i < times; i++)
            {
                breaker.RecordFailure();
            }
        }
    }

    public class BackoffCalculatorTests
    {
        private static BackoffCalculator Build(double jitterFraction = 0) =>
            new(TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(1000), jitterFraction);

        [Fact]
        public void WithoutJitter_TheDelayDoublesEachAttempt()
        {
            BackoffCalculator backoff = Build();

            Assert.Equal(100, backoff.Delay(1, 0).TotalMilliseconds);
            Assert.Equal(200, backoff.Delay(2, 0).TotalMilliseconds);
            Assert.Equal(400, backoff.Delay(3, 0).TotalMilliseconds);
        }

        [Fact]
        public void TheDelayIsCappedAtTheMaximum()
        {
            BackoffCalculator backoff = Build();

            Assert.Equal(1000, backoff.Delay(10, 0).TotalMilliseconds);
        }

        // Equal jitter: the delay stays inside [half, full] of the exponential value.
        [Fact]
        public void HalfJitter_SpreadsTheDelayOverHalfTheWindow()
        {
            BackoffCalculator backoff = Build(jitterFraction: 0.5);

            Assert.Equal(100, backoff.Delay(2, 0).TotalMilliseconds);
            Assert.Equal(150, backoff.Delay(2, 0.5).TotalMilliseconds);
            Assert.Equal(200, backoff.Delay(2, 0.9999999).TotalMilliseconds, 3);
        }

        [Fact]
        public void FullJitter_CanCollapseTheDelayToZero()
        {
            BackoffCalculator backoff = Build(jitterFraction: 1);

            Assert.Equal(0, backoff.Delay(3, 0).TotalMilliseconds);
        }

        [Fact]
        public void TheSameSampleAlwaysGivesTheSameDelay()
        {
            BackoffCalculator backoff = Build(jitterFraction: 0.5);

            Assert.Equal(backoff.Delay(3, 0.25), backoff.Delay(3, 0.25));
        }

        [Fact]
        public void AttemptsAreCountedFromOne()
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => Build().Delay(0, 0));
        }

        [Theory]
        [InlineData(-0.1)]
        [InlineData(1.0)]
        public void TheJitterSampleMustBeInTheHalfOpenUnitRange(double sample)
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => Build().Delay(1, sample));
        }

        [Fact]
        public void AMaximumBelowTheBase_IsRejected()
        {
            Assert.Throws<ArgumentOutOfRangeException>(
                () => new BackoffCalculator(TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(1), 0));
        }
    }

    public class ConcurrencyGateTests
    {
        private static readonly TimeSpan NoWait = TimeSpan.Zero;

        [Fact]
        public async Task TheGateAdmitsUpToItsCapacity()
        {
            using var gate = new ConcurrencyGate(2);

            IDisposable? first = await gate.TryEnterAsync(NoWait, CancellationToken.None);
            IDisposable? second = await gate.TryEnterAsync(NoWait, CancellationToken.None);

            Assert.NotNull(first);
            Assert.NotNull(second);
            Assert.Equal(2, gate.InFlight);
        }

        [Fact]
        public async Task ASaturatedGateRefusesInsteadOfQueueing()
        {
            using var gate = new ConcurrencyGate(1);
            IDisposable? held = await gate.TryEnterAsync(NoWait, CancellationToken.None);

            IDisposable? refused = await gate.TryEnterAsync(NoWait, CancellationToken.None);

            Assert.NotNull(held);
            Assert.Null(refused);
        }

        [Fact]
        public async Task ReleasingALeaseFreesTheSlot()
        {
            using var gate = new ConcurrencyGate(1);
            IDisposable? held = await gate.TryEnterAsync(NoWait, CancellationToken.None);

            held!.Dispose();

            Assert.Equal(0, gate.InFlight);
            Assert.NotNull(await gate.TryEnterAsync(NoWait, CancellationToken.None));
        }

        [Fact]
        public async Task DisposingALeaseTwice_DoesNotHandOutAnExtraSlot()
        {
            using var gate = new ConcurrencyGate(1);
            IDisposable? held = await gate.TryEnterAsync(NoWait, CancellationToken.None);

            held!.Dispose();
            held.Dispose();

            Assert.Equal(0, gate.InFlight);
        }

        [Fact]
        public void ACapacityBelowOne_IsRejected()
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => new ConcurrencyGate(0));
        }
    }
}
