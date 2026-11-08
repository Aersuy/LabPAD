using http_contracts.Configuration;
using System.Net;

namespace DataWarehouse.Configuration
{
    // Settings of one warehouse instance. Several instances share one store, so the
    // proxy can load balance between them without any data synchronisation.
    public sealed class WarehouseSettings
    {
        public required string NodeName { get; init; }
        public required IPAddress BindIp { get; init; }
        public required int BindPort { get; init; }
        public required string DbPath { get; init; }
        public required string LogPath { get; init; }

        // Lease given to a receiver when a delivery is pulled: after it expires the
        // delivery becomes due again, so a receiver that dies does not lose messages.
        public required TimeSpan AckTimeout { get; init; }
        public required int MaxDeliveryAttempts { get; init; }
        public required int MaxDeliveryBatch { get; init; }
        public required TimeSpan RetryDelay { get; init; }

        public static WarehouseSettings FromEnvironment(EnvironmentReader environment)
        {
            ArgumentNullException.ThrowIfNull(environment);
            return new WarehouseSettings
            {
                NodeName = environment.Text("DW_NODE_NAME", "dw"),
                BindIp = ParseIp(environment.Text("DW_BIND_IP", "0.0.0.0")),
                BindPort = environment.Integer("DW_BIND_PORT", 7001),
                DbPath = environment.Text("DW_DB_PATH", "warehouse.db"),
                LogPath = environment.Text("DW_LOG_PATH", "warehouse.log"),
                AckTimeout = environment.Milliseconds("DW_ACK_TIMEOUT_MS", TimeSpan.FromSeconds(30)),
                MaxDeliveryAttempts = environment.Integer("DW_MAX_ATTEMPTS", 5),
                MaxDeliveryBatch = environment.Integer("DW_MAX_BATCH", 10),
                RetryDelay = environment.Milliseconds("DW_RETRY_DELAY_MS", TimeSpan.FromSeconds(5)),
            };
        }

        private static IPAddress ParseIp(string value)
        {
            if (!IPAddress.TryParse(value, out IPAddress? ip))
            {
                throw new InvalidDataException($"DW_BIND_IP is not an IP address: '{value}'");
            }
            return ip;
        }
    }
}
