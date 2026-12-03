using System.Security.Cryptography;
using System.Text;

namespace WarehouseMcp.Security
{
    // The MCP endpoint is published as /mcp/<token> and served internally at /mcp.
    // A request to /mcp with a wrong or missing token gets 404, the same answer as a
    // path that does not exist, so the endpoint cannot be found by probing.
    public sealed class AccessTokenGate
    {
        public const string EndpointPath = "/mcp";

        private readonly RequestDelegate _next;
        private readonly byte[]? _token;

        // An empty token means anonymous access, allowed only by MCP_ALLOW_ANONYMOUS.
        public AccessTokenGate(RequestDelegate next, string? token)
        {
            _next = next;
            _token = string.IsNullOrEmpty(token) ? null : Encoding.UTF8.GetBytes(token);
        }

        public Task InvokeAsync(HttpContext context)
        {
            PathString path = context.Request.Path;
            if (!path.StartsWithSegments(EndpointPath, out PathString rest))
            {
                return _next(context);
            }
            if (_token is null)
            {
                context.Request.Path = EndpointPath;
                return _next(context);
            }
            string presented = rest.HasValue ? rest.Value!.Trim('/') : string.Empty;
            // Constant time, so the comparison does not leak how much of a guess was right.
            if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(presented), _token))
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return Task.CompletedTask;
            }
            context.Request.Path = EndpointPath;
            return _next(context);
        }
    }
}
