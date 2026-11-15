using System.Collections.Concurrent;
using System.Net;

namespace UnitTests.Http
{
    // Stands in for the warehouse nodes behind the proxy. Each upstream authority gets
    // its own behaviour, so a single node can be made slow, broken or unreachable
    // while the others keep answering.
    public sealed class StubUpstreamHandler : HttpMessageHandler
    {
        private readonly ConcurrentDictionary<string, UpstreamBehavior> _behaviors = new();
        private readonly ConcurrentDictionary<string, int> _callCounts = new();
        private readonly ConcurrentQueue<string> _calls = new();

        public void Respond(string authority, UpstreamBehavior behavior) => _behaviors[authority] = behavior;

        public int CallsTo(string authority) => _callCounts.TryGetValue(authority, out int count) ? count : 0;

        public IReadOnlyList<string> Calls => _calls.ToArray();

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string authority = request.RequestUri!.Authority;
            _callCounts.AddOrUpdate(authority, 1, (_, count) => count + 1);
            _calls.Enqueue($"{authority} {request.Method} {request.RequestUri.PathAndQuery}");

            UpstreamBehavior behavior = _behaviors.TryGetValue(authority, out UpstreamBehavior? configured)
                ? configured
                : UpstreamBehavior.Ok("{}");
            return await behavior.RespondAsync(request, cancellationToken);
        }
    }

    // One upstream's reaction to a request.
    public sealed class UpstreamBehavior
    {
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _respond;

        private UpstreamBehavior(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond)
        {
            _respond = respond;
        }

        public Task<HttpResponseMessage> RespondAsync(HttpRequestMessage request, CancellationToken ct) =>
            _respond(request, ct);

        public static UpstreamBehavior Ok(string body) => Status(HttpStatusCode.OK, body);

        public static UpstreamBehavior Status(HttpStatusCode statusCode, string body) =>
            new((_, _) => Task.FromResult(Reply(statusCode, body)));

        // A node that answers but is broken: 5xx counts against its breaker.
        public static UpstreamBehavior ServerError() =>
            Status(HttpStatusCode.InternalServerError, """{"error":"boom"}""");

        // A node that is working correctly and rejecting the request: must not count
        // against its breaker.
        public static UpstreamBehavior BadRequest() =>
            Status(HttpStatusCode.BadRequest, """{"error":"InvalidRequest"}""");

        // A node that never answers, so the attempt ends on its timeout.
        public static UpstreamBehavior Hang() => new(async (_, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            throw new UnreachableException();
        });

        // A node that cannot be reached at all.
        public static UpstreamBehavior Unreachable() =>
            new((_, _) => Task.FromException<HttpResponseMessage>(new HttpRequestException("connection refused")));

        // Answers, but only after the given delay.
        public static UpstreamBehavior Slow(TimeSpan delay, string body) => new(async (_, ct) =>
        {
            await Task.Delay(delay, ct);
            return Reply(HttpStatusCode.OK, body);
        });

        // Holds the reply until the test releases the gate, so a test can decide what
        // happens while this request is in flight.
        public static UpstreamBehavior Gated(Task gate, string body) => new(async (_, ct) =>
        {
            await gate.WaitAsync(ct);
            return Reply(HttpStatusCode.OK, body);
        });

        // One behaviour for the given method, another for everything else, so a node
        // can answer reads while its writes fail.
        public static UpstreamBehavior ForMethod(string method, UpstreamBehavior forMethod, UpstreamBehavior otherwise) =>
            new((request, ct) => string.Equals(request.Method.Method, method, StringComparison.OrdinalIgnoreCase)
                ? forMethod.RespondAsync(request, ct)
                : otherwise.RespondAsync(request, ct));

        private static HttpResponseMessage Reply(HttpStatusCode statusCode, string body) => new(statusCode)
        {
            Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json"),
        };
    }

    internal sealed class UnreachableException : Exception
    {
        public UnreachableException() : base("A hanging upstream must never answer") { }
    }
}
