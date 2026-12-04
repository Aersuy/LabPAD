using http_contracts.Configuration;
using shared.Logging;
using WarehouseMcp.Configuration;

// MCP server of part 4. It lets Claude (a custom connector on claude.ai) observe and
// operate the deployed system: health and metrics of the proxy and the nodes, the
// messages and their deliveries, the Cloud Logging logs, and fault injection for
// resilience experiments. Streamable HTTP transport, stateless, behind /mcp/<token>.
McpSettings settings = McpSettings.FromEnvironment(EnvironmentReader.FromProcess());
var logger = new FileLogger(settings.LogPath);

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.ConfigureKestrel(kestrel => kestrel.Listen(settings.BindIp, settings.BindPort));
builder.Logging.SetMinimumLevel(LogLevel.Warning);
builder.Services.AddWarehouseMcp(
    settings, logger, McpComposition.CreateGateway(settings), McpComposition.CreateLogReader(settings));

var app = builder.Build();
app.UseWarehouseMcp(settings);

logger.Log("Mcp", "Info",
    $"MCP server {settings.Version} listening on {settings.BindIp}:{settings.BindPort}, warehouse at {settings.WarehouseUrl}, " +
    $"nodes: {string.Join(", ", settings.Nodes.Select(n => n.Name))}, operations: {settings.OperationsEnabled}");
await app.RunAsync();
