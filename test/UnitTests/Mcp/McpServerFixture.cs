using http_contracts.Configuration;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using shared.Logging;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using UnitTests.Http;
using WarehouseMcp.Configuration;
using WarehouseMcp.Gateway;
using WarehouseMcp.Logs;

namespace UnitTests.Mcp
{
    // The real MCP server in process over TestServer, composed exactly as Program.cs
    // composes it, in front of a real warehouse node (standing in for the proxy).
    // Requests are plain MCP JSON-RPC over the streamable HTTP transport, which is
    // what a Claude custom connector sends.
    public sealed class McpServerFixture : IAsyncDisposable
    {
        public const string Token = "test-token-0123456789";

        private readonly WebApplication _app;
        private readonly string _logPath;
        private int _nextId;

        private McpServerFixture(WebApplication app, WarehouseServerFixture warehouse, string logPath)
        {
            _app = app;
            _logPath = logPath;
            Warehouse = warehouse;
            Client = app.GetTestClient();
        }

        public HttpClient Client { get; }
        public WarehouseServerFixture Warehouse { get; }

        public static async Task<McpServerFixture> StartAsync(bool operations = true)
        {
            WarehouseServerFixture warehouse = await WarehouseServerFixture.StartAsync("dw-1");
            string logPath = Path.Combine(Path.GetTempPath(), $"mcp-test-{Guid.NewGuid():N}.log");
            McpSettings settings = McpSettings.FromEnvironment(new EnvironmentReader(new Dictionary<string, string?>
            {
                ["MCP_WAREHOUSE_URL"] = "http://dw-1:7001",
                ["MCP_NODES"] = "dw-1=http://dw-1:7001",
                ["MCP_ACCESS_TOKEN"] = Token,
                ["MCP_OPERATIONS_ENABLED"] = operations.ToString(),
                ["MCP_LOG_PATH"] = logPath,
                ["LABPAD_VERSION"] = "test-sha",
            }));

            // Both the "proxy" and the node calls land on the in-process node.
            var proxy = new HttpClient(warehouse.Handler) { BaseAddress = settings.WarehouseUrl };
            var nodes = new HttpClient(warehouse.Handler);
            var gateway = new WarehouseGateway(proxy, nodes, settings.Nodes);

            WebApplicationBuilder builder = WebApplication.CreateBuilder();
            builder.WebHost.UseTestServer();
            builder.Services.AddWarehouseMcp(settings, new FileLogger(logPath), gateway, new NoLogReader());
            WebApplication app = builder.Build();
            app.UseWarehouseMcp(settings);
            await app.StartAsync();
            return new McpServerFixture(app, warehouse, logPath);
        }

        public Task<HttpResponseMessage> PostAsync(string path, string method, object? parameters)
        {
            var body = new JsonObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = Interlocked.Increment(ref _nextId),
                ["method"] = method,
                ["params"] = parameters is null ? new JsonObject() : JsonSerializer.SerializeToNode(parameters),
            };
            var request = new HttpRequestMessage(HttpMethod.Post, path)
            {
                Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
            };
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
            request.Headers.Add("MCP-Protocol-Version", "2025-06-18");
            return Client.SendAsync(request);
        }

        // The JSON-RPC result of one call; the transport may frame it as SSE.
        public async Task<JsonNode> CallAsync(string method, object? parameters = null)
        {
            using HttpResponseMessage reply = await PostAsync($"/mcp/{Token}", method, parameters);
            string text = await reply.Content.ReadAsStringAsync();
            Assert.True(reply.IsSuccessStatusCode, $"HTTP {(int)reply.StatusCode}: {text}");
            string json = text.Contains("data:")
                ? string.Join("", text.Split('\n').Where(l => l.StartsWith("data:")).Select(l => l["data:".Length..].Trim()))
                : text;
            JsonNode envelope = JsonNode.Parse(json)!;
            Assert.True(envelope["error"] is null, $"JSON-RPC error: {envelope["error"]?.ToJsonString()}");
            return envelope["result"]!;
        }

        // A tool call, returning the text the tool produced (JSON for an object result).
        public async Task<(bool IsError, string Text)> CallToolAsync(string name, object? arguments = null)
        {
            JsonNode result = await CallAsync("tools/call", new { name, arguments = arguments ?? new { } });
            string text = string.Join("", result["content"]!.AsArray().Select(c => c!["text"]?.GetValue<string>() ?? ""));
            return (result["isError"]?.GetValue<bool>() == true, text);
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await _app.StopAsync();
            await _app.DisposeAsync();
            await Warehouse.DisposeAsync();
            try { File.Delete(_logPath); } catch (IOException) { }
        }
    }
}
