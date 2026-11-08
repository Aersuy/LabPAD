namespace http_contracts.Contracts
{
    // Error body returned for every 4xx and 5xx produced by the warehouse or the proxy.
    public class ErrorResource
    {
        public string Error { get; set; } = string.Empty;
        public string Detail { get; set; } = string.Empty;
    }
}
