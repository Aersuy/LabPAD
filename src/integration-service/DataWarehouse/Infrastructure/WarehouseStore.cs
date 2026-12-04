using DataWarehouse.Configuration;
using db_service.Implementation;
using db_service.Interfaces;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using System.Data.Common;

namespace DataWarehouse.Infrastructure
{
    // Several warehouse nodes share one store, which is what lets the proxy send a
    // request to any of them. Two engines can hold it:
    //  - SQLite on a shared volume (part 3): WAL plus a busy timeout is what makes
    //    concurrent readers and writers on the same file safe, but only on one host.
    //  - PostgreSQL (part 4, Google Cloud SQL): a server, so the nodes can run on any host.
    // The services above the context are the same for both: every write is a single
    // conditional UPDATE or INSERT, which both engines apply atomically per row.
    public static class WarehouseStore
    {
        private const int BusyTimeoutSeconds = 30;

        static WarehouseStore() => UseTimestampsWithoutOffset();

        // The model uses DateTime without an offset, exactly as SQLite stored it.
        // Npgsql otherwise maps DateTime to timestamptz and rejects any value whose
        // Kind is not Utc, which a timestamp coming from a sender's JSON may be.
        // Npgsql reads the switch once, on first use, so it must be set before any
        // connection is opened: Program.cs calls this first thing.
        public static void UseTimestampsWithoutOffset() =>
            AppContext.SetSwitch("Npgsql.EnableLegacyTimestampBehavior", true);

        public static string ConnectionString(string dbPath) =>
            new SqliteConnectionStringBuilder
            {
                DataSource = dbPath,
                DefaultTimeout = BusyTimeoutSeconds,
                Pooling = true,
            }.ToString();

        public static IDbContextFactory<BrokerDbContext> CreateFactory(WarehouseSettings settings)
        {
            ArgumentNullException.ThrowIfNull(settings);
            return settings.DbProvider switch
            {
                StoreProvider.Postgres => CreatePostgresFactory(settings.DbConnection),
                _ => CreateFactory(settings.DbPath),
            };
        }

        public static IDbContextFactory<BrokerDbContext> CreateFactory(string dbPath)
        {
            DbContextOptions<BrokerDbContext> options = new DbContextOptionsBuilder<BrokerDbContext>()
                .UseSqlite(ConnectionString(dbPath))
                .Options;
            return new PooledDbContextFactory<BrokerDbContext>(options);
        }

        public static IDbContextFactory<BrokerDbContext> CreatePostgresFactory(string connectionString)
        {
            DbContextOptions<BrokerDbContext> options = new DbContextOptionsBuilder<BrokerDbContext>()
                .UseNpgsql(connectionString)
                .Options;
            return new PooledDbContextFactory<BrokerDbContext>(options);
        }

        // Nodes start at the same time and race to create the schema. The loser sees a
        // locked database (SQLite) or a table that already exists (PostgreSQL), and in the
        // cloud the database may still be starting: all of these are transient, so the
        // creation is retried. DbException is the common base of both providers' errors.
        public static async Task InitializeAsync(
            IMessageService2 messages, IDbContextFactory<BrokerDbContext> factory, int attempts = 10)
        {
            DbException? lastError = null;
            for (int attempt = 0; attempt < attempts; attempt++)
            {
                try
                {
                    await messages.EnsureCreatedAsync();
                    await EnableWriteAheadLogAsync(factory);
                    return;
                }
                catch (DbException ex)
                {
                    lastError = ex;
                    await Task.Delay(TimeSpan.FromMilliseconds(Math.Min(200 * (attempt + 1), 2000)));
                }
                catch (InvalidOperationException ex) when (ex.InnerException is DbException inner)
                {
                    // EF wraps a failed connection open in an InvalidOperationException.
                    lastError = inner;
                    await Task.Delay(TimeSpan.FromMilliseconds(Math.Min(200 * (attempt + 1), 2000)));
                }
            }
            throw new InvalidOperationException($"Could not initialize the store after {attempts} attempts", lastError);
        }

        // WAL is a property of the SQLite file; PostgreSQL has its own write-ahead log.
        private static async Task EnableWriteAheadLogAsync(IDbContextFactory<BrokerDbContext> factory)
        {
            await using BrokerDbContext db = await factory.CreateDbContextAsync();
            if (!db.Database.IsSqlite())
            {
                return;
            }
            await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;");
        }
    }
}
