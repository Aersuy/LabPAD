using ReverseProxy.Configuration;
using ReverseProxy.Metrics;
using ReverseProxy.Routing;
using shared.Logging;
using System.Net.Http.Headers;

namespace ReverseProxy.Pipeline
{
    // Sends one request to one upstream under three guards: the bulkhead caps the
    // concurrency towards that node, the breaker refuses nodes that keep failing, and
    // the timeout bounds the attempt. The guards are entered in that order so a
    // refused request always releases what it took.
    public sealed class UpstreamCaller
    {
        private readonly HttpClient _http;
        private readonly ProxySettings _settings;
        private readonly ProxyMetrics _metrics;
        private readonly TimeProvider _clock;
        private readonly FileLogger _logger;

        public UpstreamCaller(
            HttpClient http, ProxySettings settings, ProxyMetrics metrics, TimeProvider clock, FileLogger logger)
        {
            _http = http;
            _settings = settings;
            _metrics = metrics;
            _clock = clock;
            _logger = logger;
        }

        public async Task<UpstreamAttempt> SendAsync(Upstream upstream, ProxyRequest request, CancellationToken ct)
        {
            using IDisposable? lease = await upstream.Gate.TryEnterAsync(_settings.BulkheadWait, ct);
            if (lease is null)
            {
                _metrics.Count(ProxyEvent.BulkheadRejection);
                _logger.Log("Proxy", "Warning", $"{upstream.Name} is saturated ({upstream.Gate.Capacity} in flight)");
                return UpstreamAttempt.Of(AttemptOutcome.Rejected);
            }
            if (!upstream.Breaker.TryEnter())
            {
                _metrics.Count(ProxyEvent.BreakerShortCircuit);
                return UpstreamAttempt.Of(AttemptOutcome.ShortCircuited);
            }
            return await MeasuredSendAsync(upstream, request, ct);
        }

        private async Task<UpstreamAttempt> MeasuredSendAsync(Upstream upstream, ProxyRequest request, CancellationToken ct)
        {
            _metrics.Count(ProxyEvent.UpstreamAttempt);
            long startedAt = _clock.GetTimestamp();
            try
            {
                UpstreamAttempt attempt = await SendOnceAsync(upstream, request, ct);
                Record(upstream, attempt.Outcome, Elapsed(startedAt));
                return attempt;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                Record(upstream, AttemptOutcome.Timeout, Elapsed(startedAt));
                _logger.Log("Proxy", "Warning", $"{upstream.Name} timed out on {request.Method} {request.PathAndQuery}");
                return UpstreamAttempt.Of(AttemptOutcome.Timeout);
            }
            catch (HttpRequestException ex)
            {
                Record(upstream, AttemptOutcome.TransportError, Elapsed(startedAt));
                _logger.Log("Proxy", "Warning", $"{upstream.Name} unreachable: {ex.Message}");
                return UpstreamAttempt.Of(AttemptOutcome.TransportError);
            }
        }

        private async Task<UpstreamAttempt> SendOnceAsync(Upstream upstream, ProxyRequest request, CancellationToken ct)
        {
            using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(_settings.UpstreamTimeout);

            using HttpRequestMessage message = BuildMessage(upstream, request);
            using HttpResponseMessage reply = await _http.SendAsync(
                message, HttpCompletionOption.ResponseContentRead, timeout.Token);

            ProxyResponse response = await ReadResponseAsync(upstream, reply, timeout.Token);
            return new UpstreamAttempt(
                response.IsUpstreamFailure ? AttemptOutcome.UpstreamError : AttemptOutcome.Success,
                response);
        }

        private static HttpRequestMessage BuildMessage(Upstream upstream, ProxyRequest request)
        {
            var message = new HttpRequestMessage(
                new HttpMethod(request.Method), new Uri(upstream.BaseUri, request.PathAndQuery));
            if (request.Accept.Length > 0)
            {
                message.Headers.TryAddWithoutValidation("Accept", request.Accept);
            }
            if (request.IsWrite)
            {
                message.Content = BuildContent(request);
            }
            return message;
        }

        private static ByteArrayContent BuildContent(ProxyRequest request)
        {
            var content = new ByteArrayContent(request.Body);
            if (!string.IsNullOrWhiteSpace(request.ContentType) &&
                MediaTypeHeaderValue.TryParse(request.ContentType, out MediaTypeHeaderValue? mediaType))
            {
                content.Headers.ContentType = mediaType;
            }
            return content;
        }

        private static async Task<ProxyResponse> ReadResponseAsync(
            Upstream upstream, HttpResponseMessage reply, CancellationToken ct) => new()
            {
                StatusCode = (int)reply.StatusCode,
                ContentType = reply.Content.Headers.ContentType?.ToString(),
                Body = await reply.Content.ReadAsByteArrayAsync(ct),
                UpstreamName = upstream.Name,
            };

        // A 4xx is the upstream working correctly and must not open its breaker;
        // only 5xx, timeouts and transport errors count against the node.
        private void Record(Upstream upstream, AttemptOutcome outcome, double milliseconds)
        {
            if (outcome == AttemptOutcome.Success)
            {
                upstream.RecordSuccess(milliseconds);
                return;
            }
            _metrics.Count(ProxyEvent.UpstreamFailure);
            upstream.RecordFailure(milliseconds);
        }

        private double Elapsed(long startedAt) => _clock.GetElapsedTime(startedAt).TotalMilliseconds;
    }
}
