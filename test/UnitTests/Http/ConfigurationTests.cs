using DataWarehouse.Configuration;
using DataWarehouse.Infrastructure;
using http_contracts.Configuration;
using receiversHttp;
using ReverseProxy.Configuration;
using ReverseProxy.Routing;

namespace UnitTests.Http
{
    public class UpstreamDescriptorTests
    {
        [Fact]
        public void ANamedEntryKeepsItsName()
        {
            UpstreamDescriptor descriptor = UpstreamDescriptor.Parse("dw-1=http://dw-1:7001");

            Assert.Equal("dw-1", descriptor.Name);
            Assert.Equal(new Uri("http://dw-1:7001"), descriptor.BaseUri);
        }

        [Fact]
        public void AnUnnamedEntryIsNamedAfterItsAuthority()
        {
            Assert.Equal("dw-2:7001", UpstreamDescriptor.Parse("http://dw-2:7001").Name);
        }

        [Fact]
        public void SurroundingWhitespaceIsIgnored()
        {
            Assert.Equal("dw-1", UpstreamDescriptor.Parse("  dw-1 = http://dw-1:7001  ").Name);
        }

        [Theory]
        [InlineData("dw-1=not-a-uri")]
        [InlineData("dw-1=ftp://dw-1")]
        [InlineData("dw-1=")]
        public void AnEntryThatIsNotAnHttpAddressIsRejected(string entry)
        {
            Assert.Throws<InvalidDataException>(() => UpstreamDescriptor.Parse(entry));
        }
    }

    public class ProxySettingsTests
    {
        private static EnvironmentReader Reader(params (string Key, string Value)[] values) =>
            new(values.ToDictionary(pair => pair.Key, pair => (string?)pair.Value, StringComparer.OrdinalIgnoreCase));

        private static EnvironmentReader WithUpstreams(params (string Key, string Value)[] extra) =>
            Reader([("PROXY_UPSTREAMS", "dw-1=http://dw-1:7001,dw-2=http://dw-2:7001"), .. extra]);

        [Fact]
        public void TheUpstreamListIsParsedIntoNodes()
        {
            ProxySettings settings = ProxySettings.FromEnvironment(WithUpstreams());

            Assert.Equal(2, settings.Upstreams.Count);
            Assert.Equal(["dw-1", "dw-2"], settings.Upstreams.Select(upstream => upstream.Name));
        }

        // Without upstreams the proxy has nothing to forward to, so it must not start.
        [Fact]
        public void AMissingUpstreamListIsRejected()
        {
            Assert.Throws<InvalidDataException>(() => ProxySettings.FromEnvironment(Reader()));
        }

        [Fact]
        public void ThePoliciesHaveUsableDefaults()
        {
            ProxySettings settings = ProxySettings.FromEnvironment(WithUpstreams());

            Assert.True(settings.MaxAttempts >= 1);
            Assert.True(settings.CacheTimeToLive > TimeSpan.Zero);
            Assert.True(settings.UpstreamTimeout > TimeSpan.Zero);
            Assert.True(settings.BreakerFailureThreshold >= 1);
            Assert.True(settings.BulkheadCapacity >= 1);
        }

        [Fact]
        public void EveryPolicyCanBeOverriddenFromTheEnvironment()
        {
            ProxySettings settings = ProxySettings.FromEnvironment(WithUpstreams(
                ("PROXY_CACHE_TTL_MS", "250"),
                ("PROXY_MAX_ATTEMPTS", "7"),
                ("PROXY_BREAKER_FAILURES", "2"),
                ("PROXY_BULKHEAD_CAPACITY", "3")));

            Assert.Equal(TimeSpan.FromMilliseconds(250), settings.CacheTimeToLive);
            Assert.Equal(7, settings.MaxAttempts);
            Assert.Equal(2, settings.BreakerFailureThreshold);
            Assert.Equal(3, settings.BulkheadCapacity);
        }

        [Fact]
        public void ABindAddressThatIsNotAnIpIsRejected()
        {
            Assert.Throws<InvalidDataException>(
                () => ProxySettings.FromEnvironment(WithUpstreams(("PROXY_BIND_IP", "localhost"))));
        }

        // The cache lives in Redis, so the stack has a usable endpoint without being
        // configured for one.
        [Fact]
        public void TheCacheBackendHasADefaultEndpointAndPrefix()
        {
            ProxySettings settings = ProxySettings.FromEnvironment(WithUpstreams());

            Assert.Equal("redis:6379", settings.RedisConnection);
            Assert.Equal("proxy:cache", settings.RedisKeyPrefix);
            Assert.True(settings.RedisOperationTimeout > TimeSpan.Zero);
        }

        [Fact]
        public void AnEmptyKeyPrefixFallsBackToTheDefault()
        {
            ProxySettings settings = ProxySettings.FromEnvironment(WithUpstreams(("PROXY_REDIS_PREFIX", "")));

            Assert.Equal("proxy:cache", settings.RedisKeyPrefix);
        }

        [Fact]
        public void TheCacheBackendCanBeOverriddenFromTheEnvironment()
        {
            ProxySettings settings = ProxySettings.FromEnvironment(WithUpstreams(
                ("PROXY_REDIS", " cache-1:6380 "),
                ("PROXY_REDIS_PREFIX", "stack-b:cache"),
                ("PROXY_REDIS_TIMEOUT_MS", "50")));

            Assert.Equal("cache-1:6380", settings.RedisConnection);
            Assert.Equal("stack-b:cache", settings.RedisKeyPrefix);
            Assert.Equal(TimeSpan.FromMilliseconds(50), settings.RedisOperationTimeout);
        }

        // The prefix is wrapped in a hash tag to build the keys, so braces or
        // whitespace of its own would produce keys nobody could find again.
        [Theory]
        [InlineData("{proxy:cache}")]
        [InlineData("proxy cache")]
        public void AKeyPrefixThatCannotBeUsedIsRejected(string prefix)
        {
            Assert.Throws<InvalidDataException>(
                () => ProxySettings.FromEnvironment(WithUpstreams(("PROXY_REDIS_PREFIX", prefix))));
        }
    }

    // Several receivers run side by side, each with its own identity, its own effect
    // file and its own log file.
    public class ReceiverSettingsTests
    {
        private static EnvironmentReader Reader(params (string Key, string Value)[] values) =>
            new(values.ToDictionary(pair => pair.Key, pair => (string?)pair.Value, StringComparer.OrdinalIgnoreCase));

        [Fact]
        public void TheLogAndTheEffectFileCarryTheReceiverName()
        {
            EnvironmentReader environment = Reader(("RECEIVER_LOG_DIR", "/data"), ("RECEIVER_EFFECTS_DIR", "/data"));

            ReceiverSettings settings = ReceiverSettings.Create("alice", ["orders"], environment);

            Assert.Equal(Path.Combine("/data", "receiver-http-alice.log"), ReceiverSettings.ResolveLogPath("alice", environment));
            Assert.Equal(Path.Combine("/data", "effects-http-alice.log"), settings.EffectsPath);
        }

        [Fact]
        public void TwoReceiversWithDifferentNamesDoNotShareALogFile()
        {
            EnvironmentReader environment = Reader(("RECEIVER_LOG_DIR", "/data"));

            Assert.NotEqual(
                ReceiverSettings.ResolveLogPath("alice", environment),
                ReceiverSettings.ResolveLogPath("bob", environment));
        }

        // One run, one file: an explicit path is what a single receiver outside docker
        // would set, and it still wins.
        [Fact]
        public void AnExplicitLogPathWins()
        {
            EnvironmentReader environment = Reader(
                ("RECEIVER_LOG_PATH", "/tmp/one.log"), ("RECEIVER_LOG_DIR", "/data"));

            Assert.Equal("/tmp/one.log", ReceiverSettings.ResolveLogPath("alice", environment));
        }

        [Fact]
        public void WithNoDirectoryTheLogIsWrittenNextToTheClient()
        {
            Assert.Equal("receiver-http-alice.log", ReceiverSettings.ResolveLogPath("alice", Reader()));
        }

        // The name is the identity, so it is normalized the same way everywhere.
        [Fact]
        public void TheNameIsNormalizedIntoTheFileNameAndTheIdentity()
        {
            EnvironmentReader environment = Reader(("RECEIVER_LOG_DIR", "/data"));

            ReceiverSettings settings = ReceiverSettings.Create("  Alice  ", ["orders"], environment);

            Assert.Equal("alice", settings.Name);
            Assert.Equal(ReceiverSettings.ResolveLogPath("alice", environment), ReceiverSettings.ResolveLogPath("  Alice  ", environment));
        }

        [Theory]
        [InlineData("orders", new[] { "orders" })]
        [InlineData("orders,billing", new[] { "orders", "billing" })]
        [InlineData(" orders , billing ", new[] { "orders", "billing" })]
        [InlineData("orders,,billing", new[] { "orders", "billing" })]
        public void SubjectsAreReadAsACommaSeparatedList(string raw, string[] expected)
        {
            Assert.Equal(expected, ReceiverSettings.ParseSubjects(raw));
        }

        // A receiver without a subject would subscribe to nothing and never be delivered to.
        [Theory]
        [InlineData("")]
        [InlineData("  ")]
        [InlineData(",")]
        [InlineData(null)]
        public void AReceiverWithoutSubjectsIsRejected(string? raw)
        {
            Assert.Throws<InvalidDataException>(() => ReceiverSettings.ParseSubjects(raw));
        }
    }

    public class WarehouseSettingsTests
    {
        private static EnvironmentReader Reader(params (string Key, string Value)[] values) =>
            new(values.ToDictionary(pair => pair.Key, pair => (string?)pair.Value, StringComparer.OrdinalIgnoreCase));

        [Fact]
        public void TheDefaultsDescribeASingleLocalNode()
        {
            WarehouseSettings settings = WarehouseSettings.FromEnvironment(Reader());

            Assert.Equal("dw", settings.NodeName);
            Assert.Equal(7001, settings.BindPort);
            Assert.True(settings.MaxDeliveryAttempts >= 1);
            Assert.True(settings.AckTimeout > TimeSpan.Zero);
        }

        [Fact]
        public void TheNodeIdentityAndStoreAreConfigurable()
        {
            WarehouseSettings settings = WarehouseSettings.FromEnvironment(Reader(
                ("DW_NODE_NAME", "dw-2"),
                ("DW_BIND_PORT", "8080"),
                ("DW_DB_PATH", "/data/shared.db")));

            Assert.Equal("dw-2", settings.NodeName);
            Assert.Equal(8080, settings.BindPort);
            Assert.Equal("/data/shared.db", settings.DbPath);
        }

        [Fact]
        public void ABindAddressThatIsNotAnIpIsRejected()
        {
            Assert.Throws<InvalidDataException>(
                () => WarehouseSettings.FromEnvironment(Reader(("DW_BIND_IP", "not-an-ip"))));
        }

        // Part 3 behaviour is the default: the local stack keeps its SQLite file.
        [Fact]
        public void TheStoreIsSqliteUnlessToldOtherwise()
        {
            Assert.Equal(StoreProvider.Sqlite, WarehouseSettings.FromEnvironment(Reader()).DbProvider);
        }

        [Theory]
        [InlineData("postgres")]
        [InlineData("PostgreSQL")]
        public void ThePostgresStoreIsSelectedWithItsConnection(string provider)
        {
            WarehouseSettings settings = WarehouseSettings.FromEnvironment(Reader(
                ("DW_DB_PROVIDER", provider),
                ("DW_DB_CONNECTION", "Host=db;Database=labpad;Username=labpad;Password=x")));

            Assert.Equal(StoreProvider.Postgres, settings.DbProvider);
            Assert.Contains("Host=db", settings.DbConnection);
        }

        // Without a connection string a postgres node could only fail later, on the
        // first request; it must refuse to start instead.
        [Fact]
        public void ThePostgresStoreWithoutAConnectionIsRejected()
        {
            Assert.Throws<InvalidDataException>(
                () => WarehouseSettings.FromEnvironment(Reader(("DW_DB_PROVIDER", "postgres"))));
        }

        [Fact]
        public void AnUnknownStoreIsRejected()
        {
            Assert.Throws<InvalidDataException>(
                () => WarehouseSettings.FromEnvironment(Reader(("DW_DB_PROVIDER", "mysql"))));
        }
    }

    public class FaultSettingsTests
    {
        [Fact]
        public void NoFaultIsInactive()
        {
            Assert.False(FaultSettings.None.IsActive);
        }

        [Fact]
        public void LatencyAloneMakesTheProfileActive()
        {
            Assert.True(FaultSettings.Create(500, 0).IsActive);
        }

        [Fact]
        public void TheFailureRateIsAppliedToTheSample()
        {
            FaultSettings fault = FaultSettings.Create(0, 30);

            Assert.True(fault.ShouldFail(0.0));
            Assert.True(fault.ShouldFail(0.29));
            Assert.False(fault.ShouldFail(0.30));
            Assert.False(fault.ShouldFail(0.99));
        }

        [Fact]
        public void AFullyFailingNodeRefusesEverySample()
        {
            FaultSettings fault = FaultSettings.Create(0, 100);

            Assert.True(fault.ShouldFail(0.0));
            Assert.True(fault.ShouldFail(0.999));
        }

        [Theory]
        [InlineData(-1, 0)]
        [InlineData(0, -1)]
        [InlineData(0, 101)]
        public void AnImpossibleProfileIsRejected(int latencyMs, double failurePercent)
        {
            Assert.Throws<InvalidDataException>(() => FaultSettings.Create(latencyMs, failurePercent));
        }

        [Fact]
        public void TheProfileCanBeSwappedAtRuntime()
        {
            var state = new FaultState(FaultSettings.None);

            state.Set(FaultSettings.Create(100, 50));

            Assert.True(state.Current.IsActive);
            Assert.Equal(50, state.Current.FailurePercent);
        }
    }

    public class RoundRobinTests
    {
        [Fact]
        public void TheRotationStartsAtTheCursorAndWrapsAround()
        {
            string[] nodes = ["a", "b", "c"];

            Assert.Equal(["a", "b", "c"], RoundRobin.Rotate(nodes, 0));
            Assert.Equal(["b", "c", "a"], RoundRobin.Rotate(nodes, 1));
            Assert.Equal(["c", "a", "b"], RoundRobin.Rotate(nodes, 2));
            Assert.Equal(["a", "b", "c"], RoundRobin.Rotate(nodes, 3));
        }

        // Every node stays in the list: the tail of the rotation is the failover order.
        [Fact]
        public void TheRotationAlwaysContainsEveryNode()
        {
            string[] nodes = ["a", "b", "c", "d"];

            Assert.Equal(nodes.Order(), RoundRobin.Rotate(nodes, 2).Order());
        }

        [Fact]
        public void ASingleNodeRotatesToItself()
        {
            Assert.Equal(["only"], RoundRobin.Rotate(["only"], 5));
        }

        [Fact]
        public void ANegativeCursorIsRejected()
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => RoundRobin.Rotate(["a"], -1));
        }

        [Fact]
        public void ThePoolSpreadsConsecutiveRequestsOverEveryNode()
        {
            using UpstreamPool pool = ProxyPipelineBuilder.BuildPool(["a", "b", "c"]);

            List<string> firstChoices = Enumerable
                .Range(0, 6)
                .Select(_ => pool.Rotation()[0].Name)
                .ToList();

            Assert.Equal(2, firstChoices.Count(name => name == "a"));
            Assert.Equal(2, firstChoices.Count(name => name == "b"));
            Assert.Equal(2, firstChoices.Count(name => name == "c"));
        }

        [Fact]
        public void APoolWithoutNodesIsRejected()
        {
            Assert.Throws<ArgumentException>(() => new UpstreamPool([]));
        }
    }
}
