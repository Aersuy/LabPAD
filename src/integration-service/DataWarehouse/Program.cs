using DataWarehouse.Configuration;
using DataWarehouse.Infrastructure;
using db_service.Implementation;
using db_service.Interfaces;
using http_contracts.Configuration;
using Microsoft.EntityFrameworkCore;
using shared.Logging;

// Data-warehouse node of part 3. Every client interaction goes over HTTP:
// PUT from the storage nodes, GET from the clients, POST for the delivery state.
// Requests are served concurrently by Kestrel, one thread pool thread per request.
WarehouseSettings settings = WarehouseSettings.FromEnvironment(EnvironmentReader.FromProcess());
var logger = new FileLogger(settings.LogPath);

IDbContextFactory<BrokerDbContext> contextFactory = WarehouseStore.CreateFactory(settings.DbPath);
var messageService = new MessageService2(contextFactory);
await WarehouseStore.InitializeAsync(messageService, contextFactory);

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.ConfigureKestrel(kestrel => kestrel.Listen(settings.BindIp, settings.BindPort));
builder.Logging.SetMinimumLevel(LogLevel.Warning);

builder.Services.AddSingleton<IMessageService2>(messageService);
builder.Services.AddSingleton<IMessageQueryService>(new MessageQueryService(contextFactory));
builder.Services.AddWarehouse(settings, logger, TimeProvider.System, () => Random.Shared.NextDouble());

var app = builder.Build();
app.UseMiddleware<FaultInjectionMiddleware>();
app.MapControllers();

logger.Log("Warehouse", "Info", $"Node {settings.NodeName} listening on {settings.BindIp}:{settings.BindPort}");
await app.RunAsync();
