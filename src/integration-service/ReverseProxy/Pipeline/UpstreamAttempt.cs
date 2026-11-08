namespace ReverseProxy.Pipeline
{
    public enum AttemptOutcome
    {
        // The upstream answered, with a status the client should see as the final answer.
        Success,
        // The upstream answered 5xx.
        UpstreamError,
        // The attempt ran out of time.
        Timeout,
        // The upstream could not be reached at all.
        TransportError,
        // The breaker refused to send, the upstream is known to be failing.
        ShortCircuited,
        // The bulkhead for this upstream was full.
        Rejected,
    }

    // Result of one attempt against one upstream. Response is present whenever the
    // upstream actually answered, so a 5xx can still be returned to the client when
    // no attempt succeeds.
    public sealed record UpstreamAttempt(AttemptOutcome Outcome, ProxyResponse? Response)
    {
        public static UpstreamAttempt Of(AttemptOutcome outcome) => new(outcome, null);
    }
}
