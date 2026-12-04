using http_contracts.Configuration;
using System.Net;

namespace WarehouseMcp.Configuration
{
    // Settings of the MCP server of part 4, parsed and validated once at startup.
    // The server is a client of the system like any other: it reaches the data
    // warehouse only through the reverse proxy, and the nodes directly only for the
    // fault-injection switch, which is per node by nature.
    public sealed class McpSettings
    {
        public required IPAddress BindIp { get; init; }
        public required int BindPort { get; init; }
        public required string LogPath { get; init; }

        // Base address of the reverse proxy, e.g. http://proxy:7000.
        public required Uri WarehouseUrl { get; init; }

        // The warehouse nodes by name, for the per-node fault switch (/admin/fault),
        // which the public entry point does not expose.
        public required IReadOnlyList<NodeEndpoint> Nodes { get; init; }

        // Deadline of one call to the proxy or to a node.
        public required TimeSpan RequestTimeout { get; init; }

        // The MCP endpoint is /mcp/<token>. A Claude custom connector is configured
        // with a URL only, so the secret travels in the path (a capability URL), over
        // HTTPS. Empty only when anonymous access is allowed explicitly, for local runs.
        public required string AccessToken { get; init; }
        public required bool AllowAnonymous { get; init; }

        // Tools that change the running system (fault injection, cache switch). Off,
        // Claude can still observe everything and publish messages.
        public required bool OperationsEnabled { get; init; }

        // Google Cloud project whose Cloud Logging receives the containers' output
        // (gcplogs driver), empty locally: then get_recent_logs reports "not configured".
        public required string LogProject { get; init; }

        // Where the system runs (a GCP region), only reported by get_deployment_info.
        public required string Region { get; init; }

        // What is deployed, written by the deployment so Claude can tell which commit runs.
        public required string Version { get; init; }
        public required string Environment { get; init; }

        public static McpSettings FromEnvironment(EnvironmentReader environment)
        {
            ArgumentNullException.ThrowIfNull(environment);
            var settings = new McpSettings
            {
                BindIp = ParseIp(environment.Text("MCP_BIND_IP", "0.0.0.0")),
                BindPort = environment.Integer("MCP_BIND_PORT", 7100),
                LogPath = environment.Text("MCP_LOG_PATH", "mcp.log"),
                WarehouseUrl = ParseHttpUri(environment.Text("MCP_WAREHOUSE_URL", "http://proxy:7000"), "MCP_WAREHOUSE_URL"),
                Nodes = environment.List("MCP_NODES").Select(NodeEndpoint.Parse).ToList(),
                RequestTimeout = environment.Milliseconds("MCP_TIMEOUT_MS", TimeSpan.FromSeconds(5)),
                AccessToken = environment.Text("MCP_ACCESS_TOKEN", string.Empty),
                AllowAnonymous = ParseSwitch(environment.Text("MCP_ALLOW_ANONYMOUS", "false"), "MCP_ALLOW_ANONYMOUS"),
                OperationsEnabled = ParseSwitch(environment.Text("MCP_OPERATIONS_ENABLED", "true"), "MCP_OPERATIONS_ENABLED"),
                LogProject = environment.Text("MCP_LOG_PROJECT", string.Empty),
                Region = environment.Text("LABPAD_REGION", string.Empty),
                Version = environment.Text("LABPAD_VERSION", "local"),
                Environment = environment.Text("LABPAD_ENVIRONMENT", "local"),
            };
            return settings.Validated();
        }

        // An MCP server reachable from the internet with no secret would let anyone
        // publish messages and break nodes, so a missing token is a startup error.
        private McpSettings Validated()
        {
            if (!AllowAnonymous && AccessToken.Length < 16)
            {
                throw new InvalidDataException(
                    "MCP_ACCESS_TOKEN must be at least 16 characters (or set MCP_ALLOW_ANONYMOUS=true for a local run)");
            }
            if (AccessToken.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-' && c != '_'))
            {
                throw new InvalidDataException("MCP_ACCESS_TOKEN may contain only letters, digits, '-' and '_' (it is a URL segment)");
            }
            return this;
        }

        private static bool ParseSwitch(string value, string name)
        {
            if (!bool.TryParse(value.Trim(), out bool parsed))
            {
                throw new InvalidDataException($"{name} must be true or false, not '{value}'");
            }
            return parsed;
        }

        private static IPAddress ParseIp(string value)
        {
            if (!IPAddress.TryParse(value, out IPAddress? ip))
            {
                throw new InvalidDataException($"MCP_BIND_IP is not an IP address: '{value}'");
            }
            return ip;
        }

        internal static Uri ParseHttpUri(string value, string name)
        {
            if (!Uri.TryCreate(value.Trim(), UriKind.Absolute, out Uri? uri)
                || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            {
                throw new InvalidDataException($"{name} is not an http(s) address: '{value}'");
            }
            return uri;
        }
    }

    // One warehouse node, "dw-1=http://10.0.1.20:7001".
    public sealed record NodeEndpoint(string Name, Uri BaseUri)
    {
        public static NodeEndpoint Parse(string entry)
        {
            int separator = entry.IndexOf('=');
            if (separator <= 0)
            {
                throw new InvalidDataException($"MCP_NODES entry must be name=url, not '{entry}'");
            }
            string name = entry[..separator].Trim();
            Uri uri = McpSettings.ParseHttpUri(entry[(separator + 1)..], "MCP_NODES");
            return new NodeEndpoint(name, uri);
        }
    }
}
