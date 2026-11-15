namespace ReverseProxy.Pipeline
{
    // Which requests the proxy may send again after an attempt that may already have
    // reached a warehouse node (a timeout, a 5xx, a broken connection). A refusal by
    // the breaker or the bulkhead never reached the node, so it can always move on.
    //
    // Every write of the API is idempotent (PUT keyed by message id, ack/nack/extend
    // keyed by message and receiver with a guard on the status), so writes are safe.
    // The one unsafe request is a GET: pulling deliveries leases them, and a pull
    // repeated blindly leases new ones while the deliveries of the lost attempt stay
    // leased to nobody until their lease expires, spending an attempt each time.
    // With a pullId the warehouse recognises the repeat and returns the same
    // deliveries, so such a pull is safe again.
    public static class RetryPolicy
    {
        public const string PullIdParameter = "pullId";

        public static bool IsReplaySafe(ProxyRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);
            return !IsDeliveryPull(request) || HasParameter(request.Query, PullIdParameter);
        }

        // GET /subscriptions/{receiverName}/deliveries
        public static bool IsDeliveryPull(ProxyRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);
            if (!string.Equals(request.Method, "GET", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            string[] segments = request.Path.Split('/', StringSplitOptions.RemoveEmptyEntries);
            return segments.Length == 3
                && string.Equals(segments[0], "subscriptions", StringComparison.OrdinalIgnoreCase)
                && string.Equals(segments[2], "deliveries", StringComparison.OrdinalIgnoreCase);
        }

        private static bool HasParameter(string query, string name) =>
            query.TrimStart('?')
                .Split('&', StringSplitOptions.RemoveEmptyEntries)
                .Select(pair => pair.Split('=', 2))
                .Any(pair => string.Equals(pair[0], name, StringComparison.OrdinalIgnoreCase)
                    && pair.Length == 2 && pair[1].Length > 0);
    }
}
