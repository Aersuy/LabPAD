using http_contracts.Client;
using ModelContextProtocol;

namespace WarehouseMcp.Tools
{
    // The SDK reports an unexpected exception to the client as a generic "an error
    // occurred", which tells Claude nothing. A failure of the system the tools observe
    // (a 503 from the proxy, a node that does not answer) is information, so it is
    // passed on as a tool error with its message.
    internal static class ToolErrors
    {
        public static async Task<T> Guard<T>(Func<Task<T>> call)
        {
            try
            {
                return await call();
            }
            catch (WarehouseRequestException ex)
            {
                throw new McpException($"The system refused the request: {ex.Message}", ex);
            }
            catch (HttpRequestException ex)
            {
                throw new McpException($"The system could not be reached: {ex.Message}", ex);
            }
            catch (TaskCanceledException ex)
            {
                throw new McpException("The system did not answer in time", ex);
            }
        }
    }
}
