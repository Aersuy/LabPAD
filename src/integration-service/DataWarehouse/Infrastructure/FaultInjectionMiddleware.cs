using http_contracts.Contracts;
using Microsoft.AspNetCore.Http.Json;

namespace DataWarehouse.Infrastructure
{
    // Applies the configured latency and failure rate before the request reaches a
    // controller. The admin path is never faulted: the control plane has to stay
    // reachable to switch the degradation back off.
    public sealed class FaultInjectionMiddleware : IMiddleware
    {
        private const string ControlPlanePrefix = "/admin";

        private readonly FaultState _state;
        private readonly Func<double> _nextSample;

        public FaultInjectionMiddleware(FaultState state, Func<double> nextSample)
        {
            _state = state;
            _nextSample = nextSample;
        }

        public async Task InvokeAsync(HttpContext context, RequestDelegate next)
        {
            ArgumentNullException.ThrowIfNull(context);
            FaultSettings fault = _state.Current;
            if (!fault.IsActive || IsControlPlane(context.Request.Path))
            {
                await next(context);
                return;
            }
            await DelayAsync(fault, context.RequestAborted);
            if (fault.ShouldFail(_nextSample()))
            {
                await WriteUnavailableAsync(context);
                return;
            }
            await next(context);
        }

        private static bool IsControlPlane(PathString path) =>
            path.StartsWithSegments(ControlPlanePrefix, StringComparison.OrdinalIgnoreCase);

        private static async Task DelayAsync(FaultSettings fault, CancellationToken ct)
        {
            if (fault.Latency > TimeSpan.Zero)
            {
                await Task.Delay(fault.Latency, ct);
            }
        }

        private static async Task WriteUnavailableAsync(HttpContext context)
        {
            context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            await context.Response.WriteAsJsonAsync(
                new ErrorResource { Error = "InjectedFault", Detail = "Node is marked unavailable" },
                context.RequestAborted);
        }
    }
}
