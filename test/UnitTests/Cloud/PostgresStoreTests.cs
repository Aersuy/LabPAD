using http_contracts.Client;
using http_contracts.Contracts;
using UnitTests.Http;

namespace UnitTests.Cloud
{
    // Integration tests of part 4: the real warehouse node on the PostgreSQL store that
    // replaces the shared SQLite file in the cloud (Amazon RDS, ADR 0009). They repeat
    // the guarantees the SQLite tests check, on the engine the cloud actually runs.
    public class PostgresStoreTests
    {
        private const string Subject = "news";

        private static MessageResource NewMessage(string content, DateTime? timeStamp = null) => new()
        {
            MessageId = Guid.CreateVersion7().ToString(),
            SenderId = Guid.CreateVersion7().ToString(),
            TimeStamp = timeStamp ?? DateTime.UtcNow,
            Version = 1,
            Subjects = [Subject],
            Content = content,
        };

        [PostgresFact]
        public async Task AMessageIsStoredPulledAndAcknowledged()
        {
            await using PostgresTestDatabase database = await PostgresTestDatabase.CreateAsync();
            await using WarehouseServerFixture node = await WarehouseServerFixture.StartAsync(
                "dw-1", postgresConnection: database.ConnectionString);
            WarehouseClient client = node.TypedClient();
            await client.PutSubscriptionAsync("alice", [Subject], default);

            StoreResultResource stored = await client.PutMessageAsync(NewMessage("hello"), default);
            DeliveryBatchResource batch = await client.PullDeliveriesAsync("alice", 10, default);
            AckResultResource ack = await client.AcknowledgeAsync("alice", Guid.Parse(stored.MessageId), default);

            Assert.Equal(1, stored.TargetReceivers);
            Assert.Equal("hello", Assert.Single(batch.Items).Message.Content);
            Assert.True(ack.Recorded);
            Assert.Empty((await client.PullDeliveriesAsync("alice", 10, default)).Items);
        }

        [PostgresFact]
        public async Task ARepeatedMessageIsReportedAsADuplicate()
        {
            await using PostgresTestDatabase database = await PostgresTestDatabase.CreateAsync();
            await using WarehouseServerFixture node = await WarehouseServerFixture.StartAsync(
                "dw-1", postgresConnection: database.ConnectionString);
            WarehouseClient client = node.TypedClient();
            MessageResource message = NewMessage("once");

            await client.PutMessageAsync(message, default);
            StoreResultResource again = await client.PutMessageAsync(message, default);

            Assert.True(again.Duplicate);
        }

        // A timestamp without an offset (Kind Unspecified) is what a sender's JSON can
        // carry. SQLite stored it as is; the PostgreSQL store must accept it too.
        [PostgresFact]
        public async Task ATimestampWithoutAnOffsetIsAccepted()
        {
            await using PostgresTestDatabase database = await PostgresTestDatabase.CreateAsync();
            await using WarehouseServerFixture node = await WarehouseServerFixture.StartAsync(
                "dw-1", postgresConnection: database.ConnectionString);
            var unspecified = new DateTime(2026, 12, 1, 10, 30, 0, DateTimeKind.Unspecified);

            StoreResultResource stored = await node.TypedClient().PutMessageAsync(NewMessage("old", unspecified), default);
            MessageResource? read = await node.TypedClient().GetMessageAsync(Guid.Parse(stored.MessageId), default);

            // The HTTP contract reads an offset-less time as local and keeps UTC (MessageResourceMapper),
            // on either store; what matters here is that the store took it and gives it back unchanged.
            Assert.NotNull(read);
            Assert.Equal(unspecified.ToUniversalTime(), read.TimeStamp.ToUniversalTime());
        }

        // The point of a database server: nodes that share nothing but the connection
        // string see the same store, so any of them can serve any request.
        [PostgresFact]
        public async Task AMessageWrittenThroughOneNodeIsDeliveredThroughAnother()
        {
            await using PostgresTestDatabase database = await PostgresTestDatabase.CreateAsync();
            await using WarehouseServerFixture first = await WarehouseServerFixture.StartAsync(
                "dw-1", postgresConnection: database.ConnectionString);
            await using WarehouseServerFixture second = await WarehouseServerFixture.StartAsync(
                "dw-2", postgresConnection: database.ConnectionString);
            await first.TypedClient().PutSubscriptionAsync("alice", [Subject], default);

            await first.TypedClient().PutMessageAsync(NewMessage("across nodes"), default);
            DeliveryBatchResource batch = await second.TypedClient().PullDeliveriesAsync("alice", 10, default);

            Assert.Equal("across nodes", Assert.Single(batch.Items).Message.Content);
        }

        // Nodes start together and race to create the schema; every one of them must
        // come up, the losers by retrying once the winner has created it.
        [PostgresFact]
        public async Task NodesStartingTogetherAllComeUp()
        {
            await using PostgresTestDatabase database = await PostgresTestDatabase.CreateAsync();

            WarehouseServerFixture[] nodes = await Task.WhenAll(
                Enumerable.Range(1, 3).Select(i => WarehouseServerFixture.StartAsync(
                    $"dw-{i}", postgresConnection: database.ConnectionString)));
            try
            {
                foreach (WarehouseServerFixture node in nodes)
                {
                    HttpResponseMessage health = await node.Client.GetAsync("/health");
                    Assert.True(health.IsSuccessStatusCode);
                }
            }
            finally
            {
                foreach (WarehouseServerFixture node in nodes)
                {
                    await node.DisposeAsync();
                }
            }
        }

        // Competing pulls on one subscription: the lease is a conditional UPDATE, so
        // each delivery goes to exactly one of the two pulls, never to both.
        [PostgresFact]
        public async Task ConcurrentPullsNeverLeaseTheSameDeliveryTwice()
        {
            await using PostgresTestDatabase database = await PostgresTestDatabase.CreateAsync();
            await using WarehouseServerFixture first = await WarehouseServerFixture.StartAsync(
                "dw-1", postgresConnection: database.ConnectionString, ackTimeoutMs: 60_000);
            await using WarehouseServerFixture second = await WarehouseServerFixture.StartAsync(
                "dw-2", postgresConnection: database.ConnectionString, ackTimeoutMs: 60_000);
            await first.TypedClient().PutSubscriptionAsync("alice", [Subject], default);
            for (int i = 0; i < 20; i++)
            {
                await first.TypedClient().PutMessageAsync(NewMessage($"m{i}"), default);
            }

            DeliveryBatchResource[] batches = await Task.WhenAll(
                first.TypedClient().PullDeliveriesAsync("alice", 10, default),
                second.TypedClient().PullDeliveriesAsync("alice", 10, default),
                first.TypedClient().PullDeliveriesAsync("alice", 10, default));

            List<string> leased = batches.SelectMany(b => b.Items).Select(d => d.Message.MessageId).ToList();
            Assert.Equal(leased.Count, leased.Distinct().Count());
        }
    }
}
