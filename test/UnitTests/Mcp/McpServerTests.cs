using System.Net;
using System.Text.Json.Nodes;

namespace UnitTests.Mcp
{
    // The MCP server end to end, over the protocol: what a Claude custom connector sees.
    public class McpServerTests
    {
        [Fact]
        public async Task InitializeAnnouncesTheServerAndItsInstructions()
        {
            await using McpServerFixture mcp = await McpServerFixture.StartAsync();

            JsonNode result = await mcp.CallAsync("initialize", new
            {
                protocolVersion = "2025-06-18",
                capabilities = new { },
                clientInfo = new { name = "test", version = "1" },
            });

            Assert.Equal("labpad-warehouse", result["serverInfo"]!["name"]!.GetValue<string>());
            Assert.Equal("test-sha", result["serverInfo"]!["version"]!.GetValue<string>());
            Assert.Contains("get_system_health", result["instructions"]!.GetValue<string>());
        }

        [Fact]
        public async Task EveryToolIsListedWithItsDescription()
        {
            await using McpServerFixture mcp = await McpServerFixture.StartAsync();

            JsonNode result = await mcp.CallAsync("tools/list");

            List<string> names = result["tools"]!.AsArray().Select(t => t!["name"]!.GetValue<string>()).ToList();
            Assert.Contains("get_system_health", names);
            Assert.Contains("find_undelivered_messages", names);
            Assert.Contains("publish_message", names);
            Assert.Contains("set_node_fault", names);
            Assert.All(result["tools"]!.AsArray(), t => Assert.False(string.IsNullOrWhiteSpace(t!["description"]?.GetValue<string>())));
        }

        // With MCP_OPERATIONS_ENABLED=false Claude can observe but not change the system.
        [Fact]
        public async Task OperationsToolsAreAbsentWhenDisabled()
        {
            await using McpServerFixture mcp = await McpServerFixture.StartAsync(operations: false);

            JsonNode result = await mcp.CallAsync("tools/list");

            List<string> names = result["tools"]!.AsArray().Select(t => t!["name"]!.GetValue<string>()).ToList();
            Assert.Contains("get_system_health", names);
            Assert.DoesNotContain("set_node_fault", names);
            Assert.DoesNotContain("set_proxy_cache", names);
        }

        [Theory]
        [InlineData("/mcp")]
        [InlineData("/mcp/wrong-token-0123456789")]
        [InlineData("/mcp/test-token-012345678")]
        public async Task TheEndpointIsHiddenWithoutTheRightToken(string path)
        {
            await using McpServerFixture mcp = await McpServerFixture.StartAsync();

            using HttpResponseMessage reply = await mcp.PostAsync(path, "tools/list", null);

            Assert.Equal(HttpStatusCode.NotFound, reply.StatusCode);
        }

        [Fact]
        public async Task APublishedMessageIsStoredAndListed()
        {
            await using McpServerFixture mcp = await McpServerFixture.StartAsync();

            (bool publishFailed, string published) = await mcp.CallToolAsync(
                "publish_message", new { subjects = new[] { "orders" }, content = "from claude" });
            (_, string listed) = await mcp.CallToolAsync("list_messages", new { subject = "orders" });

            Assert.False(publishFailed, published);
            Assert.Contains("from claude", listed);
        }

        // The diagnostic Claude relies on: a delivery that is not acknowledged shows up,
        // with its state, and disappears once the receiver acks it.
        [Fact]
        public async Task AnUnacknowledgedDeliveryIsFoundUntilItIsAcked()
        {
            await using McpServerFixture mcp = await McpServerFixture.StartAsync();
            var warehouse = mcp.Warehouse.TypedClient();
            await warehouse.PutSubscriptionAsync("alice", ["orders"], default);
            (_, string published) = await mcp.CallToolAsync(
                "publish_message", new { subjects = new[] { "orders" }, content = "stuck?" });
            string messageId = JsonNode.Parse(published)!["messageId"]!.GetValue<string>();

            (_, string before) = await mcp.CallToolAsync("find_undelivered_messages", new { scan = 10 });
            await warehouse.PullDeliveriesAsync("alice", 10, default);
            await warehouse.AcknowledgeAsync("alice", Guid.Parse(messageId), default);
            (_, string after) = await mcp.CallToolAsync("find_undelivered_messages", new { scan = 10 });

            Assert.Equal(1, JsonNode.Parse(before)!["withProblems"]!.GetValue<int>());
            Assert.Contains(messageId, before);
            Assert.Equal(0, JsonNode.Parse(after)!["withProblems"]!.GetValue<int>());
        }

        [Fact]
        public async Task AFaultSetOnANodeIsVisibleAndCanBeCleared()
        {
            await using McpServerFixture mcp = await McpServerFixture.StartAsync();

            (bool failed, string set) = await mcp.CallToolAsync("set_node_fault", new { node = "dw-1", latencyMs = 10 });
            (_, string nodes) = await mcp.CallToolAsync("list_nodes");
            await mcp.CallToolAsync("set_node_fault", new { node = "dw-1" });
            (_, string cleared) = await mcp.CallToolAsync("list_nodes");

            Assert.False(failed, set);
            Assert.True(JsonNode.Parse(nodes)![0]!["faultActive"]!.GetValue<bool>());
            Assert.False(JsonNode.Parse(cleared)![0]!["faultActive"]!.GetValue<bool>());
        }

        // A node failing every request also fails /health: the fault is still reported,
        // read from the control plane, and the node is "faulted", not down without a fault.
        [Fact]
        public async Task ANodeFailingEveryRequestIsReportedAsFaulted()
        {
            await using McpServerFixture mcp = await McpServerFixture.StartAsync();
            await mcp.CallToolAsync("set_node_fault", new { node = "dw-1", failurePercent = 100 });

            (bool failed, string text) = await mcp.CallToolAsync("list_nodes");

            Assert.False(failed, text);
            JsonNode node = JsonNode.Parse(text)![0]!;
            Assert.Equal("faulted", node["status"]!.GetValue<string>());
            Assert.True(node["faultActive"]!.GetValue<bool>());
            Assert.Equal(100, node["failurePercent"]!.GetValue<double>());
        }

        [Fact]
        public async Task AnUnknownNodeIsReportedAsAToolError()
        {
            await using McpServerFixture mcp = await McpServerFixture.StartAsync();

            (bool failed, string text) = await mcp.CallToolAsync("set_node_fault", new { node = "dw-9", latencyMs = 10 });

            Assert.True(failed);
            Assert.Contains("dw-9", text);
        }

        // A failure of the observed system is information for Claude, not a generic error.
        [Fact]
        public async Task AFailingWarehouseIsReportedWithItsStatus()
        {
            await using McpServerFixture mcp = await McpServerFixture.StartAsync();
            await mcp.CallToolAsync("set_node_fault", new { node = "dw-1", failurePercent = 100 });

            (bool failed, string text) = await mcp.CallToolAsync(
                "publish_message", new { subjects = new[] { "orders" }, content = "x" });

            Assert.True(failed);
            Assert.Contains("503", text);
        }

        [Fact]
        public async Task TheDeploymentInfoNamesTheVersion()
        {
            await using McpServerFixture mcp = await McpServerFixture.StartAsync();

            (_, string info) = await mcp.CallToolAsync("get_deployment_info");

            Assert.Equal("test-sha", JsonNode.Parse(info)!["version"]!.GetValue<string>());
        }

        // Locally there is no Cloud Logging project: the tool says so instead of failing.
        [Fact]
        public async Task LogsWithoutALogProjectAreReportedAsNotConfigured()
        {
            await using McpServerFixture mcp = await McpServerFixture.StartAsync();

            (bool failed, string text) = await mcp.CallToolAsync("get_recent_logs", new { service = "dw-1" });

            Assert.False(failed, text);
            Assert.False(JsonNode.Parse(text)!["configured"]!.GetValue<bool>());
        }
    }
}
