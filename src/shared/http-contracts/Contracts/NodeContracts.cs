namespace http_contracts.Contracts
{
    // Reply of GET /health on a warehouse node. It is a manual probe (curl, scripts):
    // the proxy does not poll it and docker-compose defines no healthcheck. The proxy
    // detects a failing node passively, from the real traffic, through the circuit
    // breaker of that node (see doc/adr/0006-detectie-pasiva-a-nodurilor.md).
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
