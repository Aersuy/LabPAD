using ReverseProxy.Configuration;
using ReverseProxy.Metrics;
using ReverseProxy.Resilience;
using ReverseProxy.Routing;
using shared.Logging;
using System.Text;
using System.Text.Json;
using http_contracts.Contracts;

namespace ReverseProxy.Pipeline
{
    // Tries the request against the upstreams in round robin order, waiting a little
    // longer between attempts. Every write of the warehouse API is idempotent (PUT is
    // keyed by message id, ack/nack/extend by message and receiver), so a retry can
    // never duplicate an effect.
    public sealed class RetryingForwarder : IRequestForwarder
    {
        private readonly UpstreamPool _pool;
        private readonly UpstreamCaller _caller;
        private readonly BackoffCalculator _backoff;
        private readonly ProxySettings _settings;
        private readonly ProxyMetrics _metrics;
        private readonly Func<double> _jitterSampler;
        private readonly FileLogger _logger;

        public RetryingForwarder(
            UpstreamPool pool,
            UpstreamCaller caller,
            BackoffCalculator backoff,
            ProxySettings settings,
            ProxyMetrics metrics,
            Func<double> jitterSampler,
            FileLogger logger)
        {
            _pool = pool;
            _caller = caller;
            _backoff = backoff;
            _settings = settings;
            _metrics = metrics;
            _jitterSampler = jitterSampler;
            _logger = logger;
        }

        public async Task<ProxyResponse> ForwardAsync(ProxyRequest request, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(request);
            IReadOnlyList<Upstream> rotation = _pool.Rotation();
            ProxyResponse? lastAnswer = null;

            for (int attempt = 1; attempt <= _settings.MaxAttempts; attempt++)
            {
                Upstream upstream = rotation[(attempt - 1) % rotation.Count];
                UpstreamAttempt result = await _caller.SendAsync(upstream, request, ct);
                if (result.Outcome == AttemptOutcome.Success)
                {
                    return result.Response!;
                }
                lastAnswer = result.Response ?? lastAnswer;
                await WaitBeforeNextAttemptAsync(attempt, request, result.Outcome, ct);
            }
            return lastAnswer ?? Unavailable(request);
        }

        private async Task WaitBeforeNextAttemptAsync(
            int attempt, ProxyRequest request, AttemptOutcome outcome, CancellationToken ct)
        {
            if (attempt >= _settings.MaxAttempts)
            {
                return;
            }
            _metrics.Count(ProxyEvent.Retry);
            TimeSpan delay = _backoff.Delay(attempt, _jitterSampler());
            _logger.Log("Proxy", "Info",
                $"Retrying {request.Method} {request.PathAndQuery} after {outcome} in {delay.TotalMilliseconds:F0}ms");
            await Task.Delay(delay, ct);
        }

        // No upstream even answered: the proxy refuses on their behalf rather than
        // holding the client until it gives up.
        private ProxyResponse Unavailable(ProxyRequest request)
        {
            _logger.Log("Proxy", "Error",
                $"No upstream served {request.Method} {request.PathAndQuery} in {_settings.MaxAttempts} attempts");
            var error = new ErrorResource
            {
                Error = "UpstreamUnavailable",
                Detail = $"No warehouse node answered in {_settings.MaxAttempts} attempts",
            };
            return new ProxyResponse
            {
                StatusCode = StatusCodes.Status503ServiceUnavailable,
                ContentType = "application/json; charset=utf-8",
                Body = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(error)),
                UpstreamName = string.Empty,
            };
        }
    }
}
