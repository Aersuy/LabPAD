namespace http_contracts.Client
{
    // The warehouse (or the proxy in front of it) refused a request. The status code
    // decides what the caller should do: retry the same request, or give up on it.
    public sealed class WarehouseRequestException : Exception
    {
        public WarehouseRequestException(int statusCode, string detail)
            : base($"HTTP {statusCode}: {detail}")
        {
            StatusCode = statusCode;
            Detail = detail;
        }

        public int StatusCode { get; }
        public string Detail { get; }

        // 5xx and the two throttling codes mean "later, with the same request".
        // Anything else is a rejection that resending will not fix.
        public bool IsRetryable => StatusCode >= 500 || StatusCode == 408 || StatusCode == 429;
    }
}
