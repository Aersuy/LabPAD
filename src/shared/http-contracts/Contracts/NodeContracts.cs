namespace http_contracts.Contracts
{
    // Reply of GET /health on a warehouse node, polled by the proxy and by docker.
    public class HealthResource
    {
        public string Node { get; set; } = string.Empty;
        public string Status { get; set; } = string.Empty;
        public bool FaultActive { get; set; }
    }

    // Body of POST /admin/fault: makes one warehouse node slow or unavailable
    // so the resilience policies of the proxy can be observed.
    public class FaultRequest
    {
        public int LatencyMs { get; set; }
        public double FailurePercent { get; set; }
    }

    public class FaultStateResource
    {
        public string Node { get; set; } = string.Empty;
        public int LatencyMs { get; set; }
        public double FailurePercent { get; set; }
    }
}
