using http_contracts.Client;
using http_contracts.Configuration;
using receivers.Implementation;
using receivers.Interfaces;
using receiversHttp;
using shared.Logging;

// Part 3 receiver. It talks to the proxy, never to a warehouse node directly.
EnvironmentReader environment = EnvironmentReader.FromProcess();
var logger = new FileLogger(environment.Text("RECEIVER_LOG_PATH", "receiver-http.log"));

ClientEndpointSettings endpoint = ClientEndpointSettings.Create(
    ResolveUrl(environment),
    ResolveFormat(environment),
    environment.Integer("WAREHOUSE_TIMEOUT_MS", 10000));

ReceiverSettings settings;
try
{
    settings = ReceiverSettings.Create(ResolveName(environment), ReadSubjects(), environment);
}
catch (InvalidDataException ex)
{
    logger.Log("Receiver", "Error", ex.Message);
    return;
}

using HttpClient http = WarehouseClientFactory.CreateHttpClient(endpoint);
var warehouse = new WarehouseClient(http, endpoint.Format);
var handlers = new Dictionary<int, IDataHandler> { [1] = new DataHandler1() };
var processor = new DeliveryProcessor(
    warehouse, settings, new EffectStore(settings.EffectsPath), handlers, logger);

logger.Log("Receiver", "Info", $"Using {endpoint.BaseAddress} with {endpoint.Format} payloads");
await new HttpReceiver(warehouse, settings, processor, logger).RunAsync(CancellationToken.None);

static string ResolveUrl(EnvironmentReader environment) =>
    Resolve(environment, "WAREHOUSE_URL", "Give proxy url (e.g. http://localhost:7000)");

static string ResolveFormat(EnvironmentReader environment) =>
    Resolve(environment, "WAREHOUSE_FORMAT", "Give payload format (json/xml), empty for json");

static string ResolveName(EnvironmentReader environment) =>
    Resolve(environment, "RECEIVER_NAME", "Give receiver username");

static List<string> ReadSubjects()
{
    Console.WriteLine("Give subjects to subscribe to (comma separated)");
    return (Console.ReadLine() ?? string.Empty)
        .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .ToList();
}

static string Resolve(EnvironmentReader environment, string variable, string prompt)
{
    string configured = environment.Text(variable, string.Empty);
    if (configured.Length > 0)
    {
        return configured;
    }
    Console.WriteLine(prompt);
    return Console.ReadLine() ?? string.Empty;
}
