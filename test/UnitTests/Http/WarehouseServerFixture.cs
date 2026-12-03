using DataWarehouse.Configuration;
using DataWarehouse.Infrastructure;
using db_service.Implementation;
using db_service.Interfaces;
using http_contracts.Client;
using http_contracts.Configuration;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using shared.Logging;

namespace UnitTests.Http
{
    // Starts the real warehouse node in process over TestServer: the same services as
    // DataWarehouse/Program.cs, without a port and on a temporary SQLite file (or on a
    // PostgreSQL database, for the part 4 store).
    // Several fixtures can share one dbPath, which is how the cluster tests check that
    // any node can answer any request.
    public sealed class WarehouseServerFixture : IAsyncDisposable
    {
        private readonly IHost _host;
        private readonly string? _ownedDbPath;
        private readonly string _logPath;

        private WarehouseServerFixture(IHost host, string? ownedDbPath, string logPath)
        {
            _host = host;
            _ownedDbPath = ownedDbPath;
            _logPath = logPath;
            Client = host.GetTestClient();
            Faults = host.Services.GetRequiredService<FaultState>();
        }

        // Just under one: it fails a node told to fail everything and spares any other
        // profile, which keeps the fault injection deterministic in tests.
        private const double DefaultFaultSample = 0.999999;

        public HttpClient Client { get; }
        public FaultState Faults { get; }

        public HttpMessageHandler Handler => _host.GetTestServer().CreateHandler();

        public WarehouseClient TypedClient(WarehouseFormat format = WarehouseFormat.Json) => new(Client, format);

        // postgresConnection switches the node to the PostgreSQL store of part 4 (the
        // database is owned by the caller, see PostgresTestDatabase); otherwise SQLite.
        public static async Task<WarehouseServerFixture> StartAsync(
            string nodeName = "dw-test",
            string? sharedDbPath = null,
            Func<double>? faultSampler = null,
            int ackTimeoutMs = 2000,
            int maxAttempts = 3,
            string? postgresConnection = null)
        {
            string id = Guid.NewGuid().ToString("N");
            string dbPath = sharedDbPath ?? Path.Combine(Path.GetTempPath(), $"warehouse-test-{id}.db");
            string logPath = Path.Combine(Path.GetTempPath(), $"warehouse-test-{id}.log");
            WarehouseSettings settings = BuildSettings(nodeName, dbPath, logPath, ackTimeoutMs, maxAttempts, postgresConnection);

            IHost host = await BuildHostAsync(settings, faultSampler ?? (() => DefaultFaultSample));
            bool ownsSqliteFile = sharedDbPath is null && postgresConnection is null;
            return new WarehouseServerFixture(host, ownsSqliteFile ? dbPath : null, logPath);
        }

        private static WarehouseSettings BuildSettings(
            string nodeName, string dbPath, string logPath, int ackTimeoutMs, int maxAttempts, string? postgresConnection) =>
            WarehouseSettings.FromEnvironment(new EnvironmentReader(new Dictionary<string, string?>
            {
                ["DW_NODE_NAME"] = nodeName,
                ["DW_DB_PATH"] = dbPath,
                ["DW_LOG_PATH"] = logPath,
                ["DW_ACK_TIMEOUT_MS"] = ackTimeoutMs.ToString(),
                ["DW_MAX_ATTEMPTS"] = maxAttempts.ToString(),
                ["DW_DB_PROVIDER"] = postgresConnection is null ? "sqlite" : "postgres",
                ["DW_DB_CONNECTION"] = postgresConnection,
            }));

        private static async Task<IHost> BuildHostAsync(WarehouseSettings settings, Func<double> faultSampler)
        {
            IDbContextFactory<BrokerDbContext> factory = WarehouseStore.CreateFactory(settings);
            var messages = new MessageService2(factory);
            await WarehouseStore.InitializeAsync(messages, factory);

            return await new HostBuilder()
                .ConfigureWebHost(web =>
                {
                    web.UseTestServer();
                    web.ConfigureServices(services => Register(services, settings, messages, factory, faultSampler));
                    web.Configure(Configure);
                })
                .StartAsync();
        }

        private static void Register(
            IServiceCollection services,
            WarehouseSettings settings,
            MessageService2 messages,
            IDbContextFactory<BrokerDbContext> factory,
            Func<double> faultSampler)
        {
            services.AddRouting();
            services.AddSingleton<IMessageService2>(messages);
            services.AddSingleton<IMessageQueryService>(new MessageQueryService(factory));
            services.AddWarehouse(settings, new FileLogger(settings.LogPath), TimeProvider.System, faultSampler);
        }

        private static void Configure(IApplicationBuilder app)
        {
            app.UseMiddleware<FaultInjectionMiddleware>();
            app.UseRouting();
            app.UseEndpoints(endpoints => endpoints.MapControllers());
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await _host.StopAsync();
            _host.Dispose();
            Delete(_logPath);
            if (_ownedDbPath is not null)
            {
                DeleteDatabase(_ownedDbPath);
            }
        }

        // SQLite in WAL mode keeps a -wal and a -shm file next to the database.
        public static void DeleteDatabase(string dbPath)
        {
            Delete(dbPath);
            Delete($"{dbPath}-wal");
            Delete($"{dbPath}-shm");
        }

        private static void Delete(string path)
        {
            try { File.Delete(path); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
