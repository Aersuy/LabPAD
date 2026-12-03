using DataWarehouse.Infrastructure;
using System.Runtime.CompilerServices;

namespace UnitTests.Cloud
{
    // Npgsql reads its timestamp switch once, the first time it is used. The tests open
    // their own connections (PostgresTestDatabase) before any warehouse node starts, so
    // the switch the node relies on is set here, when the test assembly is loaded.
    internal static class NpgsqlSwitches
    {
        [ModuleInitializer]
        internal static void Apply() => WarehouseStore.UseTimestampsWithoutOffset();
    }
}
