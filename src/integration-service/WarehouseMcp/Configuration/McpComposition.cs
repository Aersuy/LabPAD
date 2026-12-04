using ModelContextProtocol.Server;
using shared.Logging;
using WarehouseMcp.Gateway;
using WarehouseMcp.Logs;
using WarehouseMcp.Security;
using WarehouseMcp.Tools;

namespace WarehouseMcp.Configuration
{
    // Wiring of the MCP server, in one place, so the running server and the tests
    // compose exactly the same services.
    public static class McpComposition
    {
        // Sent to the client at initialization: how Claude should use the tools.
        public const string Instructions =
            "You operate LabPAD, a distributed publish/subscribe message system deployed on Google Cloud. " +
            "Senders publish messages on subjects; three data-warehouse nodes (dw-1..dw-3) store them in a shared " +
            "PostgreSQL database (Cloud SQL); receivers pull deliveries and ack them. Clients reach the nodes only " +
            "through a reverse proxy (round robin, retry with backoff, circuit breaker, bulkhead) that caches reads " +
            "in Memorystore Redis. Start with get_system_health. To explain a problem, combine its findings with " +
            "get_recent_logs of the service involved and, for stuck messages, find_undelivered_messages. " +
            "Operations tools (set_node_fault, set_proxy_cache) change the live system: say what you will change " +
            "and clear faults you set when the experiment is over.";

        public static IServiceCollection AddWarehouseMcp(
            this IServiceCollection services,
            McpSettings settings,
            FileLogger logger,
            IWarehouseGateway gateway,
            ILogReader logs)
        {
            ArgumentNullException.ThrowIfNull(services);
            services.AddSingleton(settings);
            services.AddSingleton(logger);
            services.AddSingleton(gateway);
            services.AddSingleton(logs);

            IMcpServerBuilder mcp = services
                .AddMcpServer(options =>
                {
                    options.ServerInfo = new() { Name = "labpad-warehouse", Version = settings.Version };
                    options.ServerInstructions = Instructions;
                })
                // Stateless: every request stands alone, so the server keeps no session
                // that a restart (a deployment) or a second instance would lose.
                .WithHttpTransport(transport => transport.Stateless = true)
                .WithTools<SystemTools>()
                .WithTools<MessageTools>();
            if (settings.OperationsEnabled)
            {
                mcp.WithTools<OperationsTools>();
            }
            return services;
        }

        public static WebApplication UseWarehouseMcp(this WebApplication app, McpSettings settings)
        {
            // An empty token is anonymous access, which only MCP_ALLOW_ANONYMOUS permits.
            app.UseMiddleware<AccessTokenGate>(settings.AllowAnonymous ? string.Empty : settings.AccessToken);
            // Routing must run after the gate has rewritten /mcp/<token> to /mcp; left
            // implicit, WebApplication would match the endpoint on the original path.
            app.UseRouting();
            app.MapGet("/health", () => Results.Ok(new { node = "mcp", status = "ok", version = settings.Version }));
            app.MapMcp(AccessTokenGate.EndpointPath);
            return app;
        }

        // The real gateway: the proxy by its address, the nodes by theirs.
        public static IWarehouseGateway CreateGateway(McpSettings settings)
        {
            var proxy = new HttpClient { BaseAddress = settings.WarehouseUrl, Timeout = settings.RequestTimeout };
            var nodes = new HttpClient { Timeout = settings.RequestTimeout };
            return new WarehouseGateway(proxy, nodes, settings.Nodes);
        }

        public static ILogReader CreateLogReader(McpSettings settings) =>
            string.IsNullOrWhiteSpace(settings.LogProject)
                ? new NoLogReader()
                : new CloudLoggingReader(new HttpClient { Timeout = TimeSpan.FromSeconds(10) }, settings.LogProject, TimeProvider.System);
    }
}
