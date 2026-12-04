using Npgsql;

namespace UnitTests.Cloud
{
    // Runs only where a PostgreSQL server is given in LABPAD_TEST_POSTGRES (the CI job
    // starts one as a service container, the same engine as the Cloud SQL store). Locally,
    // without it, these tests are reported as skipped instead of failing.
    public sealed class PostgresFactAttribute : FactAttribute
    {
        public const string Variable = "LABPAD_TEST_POSTGRES";

        public PostgresFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(Variable)))
            {
                Skip = $"{Variable} is not set: no PostgreSQL server to test the part 4 store against";
            }
        }
    }

    // A database of its own per test, created on the server and dropped afterwards, so
    // the tests never see each other's rows and can run in any order.
    public sealed class PostgresTestDatabase : IAsyncDisposable
    {
        private readonly string _serverConnection;

        private PostgresTestDatabase(string serverConnection, string name)
        {
            _serverConnection = serverConnection;
            Name = name;
            ConnectionString = new NpgsqlConnectionStringBuilder(serverConnection) { Database = name }.ToString();
        }

        public string Name { get; }
        public string ConnectionString { get; }

        public static async Task<PostgresTestDatabase> CreateAsync()
        {
            string server = Environment.GetEnvironmentVariable(PostgresFactAttribute.Variable)
                ?? throw new InvalidOperationException($"{PostgresFactAttribute.Variable} is not set");
            string name = $"labpad_test_{Guid.NewGuid():N}";
            await ExecuteAsync(server, $"CREATE DATABASE \"{name}\"");
            return new PostgresTestDatabase(server, name);
        }

        public async ValueTask DisposeAsync()
        {
            // Pooled connections of the nodes would keep the database busy.
            NpgsqlConnection.ClearAllPools();
            await ExecuteAsync(_serverConnection, $"DROP DATABASE IF EXISTS \"{Name}\" WITH (FORCE)");
        }

        private static async Task ExecuteAsync(string connectionString, string sql)
        {
            await using var connection = new NpgsqlConnection(connectionString);
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync();
        }
    }
}
