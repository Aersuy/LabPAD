using db_service.Implementation;
using db_service.Interfaces;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace DataWarehouse.Infrastructure
{
    // Several warehouse nodes share one store, which is what lets the proxy send a
    // request to any of them. WAL plus a busy timeout is what makes concurrent
    // readers and writers on the same SQLite file safe.
    public static class WarehouseStore
    {
        private const int BusyTimeoutSeconds = 30;

        public static string ConnectionString(string dbPath) =>
            new SqliteConnectionStringBuilder
            {
                DataSource = dbPath,
                DefaultTimeout = BusyTimeoutSeconds,
                Pooling = true,
            }.ToString();

        public static IDbContextFactory<BrokerDbContext> CreateFactory(string dbPath)
        {
            DbContextOptions<BrokerDbContext> options = new DbContextOptionsBuilder<BrokerDbContext>()
                .UseSqlite(ConnectionString(dbPath))
                .Options;
            return new PooledDbContextFactory<BrokerDbContext>(options);
        }

        // Nodes start at the same time and race to create the schema. The loser sees a
        // locked database, which is transient, so the creation is retried.
        public static async Task InitializeAsync(
            IMessageService2 messages, IDbContextFactory<BrokerDbContext> factory, int attempts = 5)
        {
            SqliteException? lastError = null;
            for (int attempt = 0; attempt < attempts; attempt++)
            {
                try
                {
                    await messages.EnsureCreatedAsync();
                    await EnableWriteAheadLogAsync(factory);
                    return;
                }
                catch (SqliteException ex)
                {
                    lastError = ex;
                    await Task.Delay(TimeSpan.FromMilliseconds(200 * (attempt + 1)));
                }
            }
            throw new InvalidOperationException($"Could not initialize the store after {attempts} attempts", lastError);
        }

        private static async Task EnableWriteAheadLogAsync(IDbContextFactory<BrokerDbContext> factory)
        {
            await using BrokerDbContext db = await factory.CreateDbContextAsync();
            await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;");
        }
    }
}
