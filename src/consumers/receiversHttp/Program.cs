using http_contracts.Client;
using http_contracts.Configuration;
using receivers.Implementation;
using receivers.Interfaces;
using receiversHttp;
using shared.Logging;

// Part 3 receiver. It talks to the proxy, never to a warehouse node directly.
// Several receivers run side by side, so the identity comes first: the log file is
// named after it, the way the effect file already is.
EnvironmentReader environment = EnvironmentReader.FromProcess();

ReceiverSettings settings;
FileLogger logger;
try
{
    string name = ResolveName(environment);
    logger = new FileLogger(ReceiverSettings.ResolveLogPath(name, environment));
    settings = ReceiverSettings.Create(name, ResolveSubjects(environment), environment);
}
catch (InvalidDataException ex)
{
    // Before the log file has a name there is nowhere to write but the console.
    Console.Error.WriteLine(ex.Message);
    return;
}

ClientEndpointSettings endpoint = ClientEndpointSettings.Create(
    ResolveUrl(environment),
    ResolveFormat(environment),
    environment.Integer("WAREHOUSE_TIMEOUT_MS", 10000));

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

static IReadOnlyList<string> ResolveSubjects(EnvironmentReader environment) =>
    ReceiverSettings.ParseSubjects(
        Resolve(environment, "RECEIVER_SUBJECTS", "Give subjects to subscribe to (comma separated)"));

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
