using http_contracts.Client;
using http_contracts.Configuration;
using providersHttp;
using shared.Logging;

// Part 3 sender. It talks to the proxy, never to a warehouse node directly.
EnvironmentReader environment = EnvironmentReader.FromProcess();
var logger = new FileLogger(ResolveLogPath(environment));

ClientEndpointSettings endpoint = ClientEndpointSettings.Create(
    ResolveUrl(environment),
    ResolveFormat(environment),
    environment.Integer("WAREHOUSE_TIMEOUT_MS", 10000));

using HttpClient http = WarehouseClientFactory.CreateHttpClient(endpoint);
var sender = new HttpSender(
    new WarehouseClient(http, endpoint.Format),
    new SenderConsole(),
    environment.Milliseconds("SENDER_RETRY_DELAY_MS", TimeSpan.FromSeconds(1)),
    logger);

logger.Log("Sender", "Info", $"Using {endpoint.BaseAddress} with {endpoint.Format} payloads");
await sender.RunAsync(CancellationToken.None);

// Several senders run side by side and an append holds the file against the other
// processes, so each writes its own log. The name defaults to the machine name, which
// under "docker compose run" is the container id, so it differs per instance.
static string ResolveLogPath(EnvironmentReader environment)
{
    string configured = environment.Text("SENDER_LOG_PATH", string.Empty);
    if (configured.Length > 0)
    {
        return configured;
    }
    string file = $"sender-http-{environment.Text("SENDER_NAME", Environment.MachineName)}.log";
    string directory = environment.Text("SENDER_LOG_DIR", string.Empty);
    return directory.Length == 0 ? file : Path.Combine(directory, file);
}

static string ResolveUrl(EnvironmentReader environment)
{
    string configured = environment.Text("WAREHOUSE_URL", string.Empty);
    if (configured.Length > 0)
    {
        return configured;
    }
    Console.WriteLine("Give proxy url (e.g. http://localhost:7000)");
    return Console.ReadLine() ?? string.Empty;
}

static string ResolveFormat(EnvironmentReader environment)
{
    string configured = environment.Text("WAREHOUSE_FORMAT", string.Empty);
    if (configured.Length > 0)
    {
        return configured;
    }
    Console.WriteLine("Give payload format (json/xml), empty for json");
    return Console.ReadLine() ?? string.Empty;
}
