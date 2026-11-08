namespace ReverseProxy.Pipeline
{
    // One stage of the proxy pipeline. The stages are composed, not inherited:
    // caching wraps retrying, retrying wraps the upstream call.
    public interface IRequestForwarder
    {
        Task<ProxyResponse> ForwardAsync(ProxyRequest request, CancellationToken ct);
    }
}
