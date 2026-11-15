using Moq;
using ReverseProxy.Caching;
using StackExchange.Redis;

namespace UnitTests.Http
{
    // How the Redis store classifies what comes back from the server. The layout and the
    // scripts are exercised against a real Redis by the evidence run; what matters here
    // is which failures the proxy is allowed to shrug off (the cache is an optimization)
    // and which ones must surface, because they would be bugs in the scripts.
    public class RedisCacheStoreTests
    {
        private static RedisCacheStore Build(Exception failure, bool isConnected = true)
        {
            var database = new Mock<IDatabase>();
            database
                .Setup(db => db.ScriptEvaluateAsync(
                    It.IsAny<string>(), It.IsAny<RedisKey[]>(), It.IsAny<RedisValue[]>(), It.IsAny<CommandFlags>()))
                .ThrowsAsync(failure);
            var redis = new Mock<IConnectionMultiplexer>();
            redis.SetupGet(connection => connection.IsConnected).Returns(isConnected);
            redis.Setup(connection => connection.GetDatabase(It.IsAny<int>(), It.IsAny<object>()))
                .Returns(database.Object);
            return new RedisCacheStore(redis.Object, "proxy:cache");
        }

        [Fact]
        public async Task ABackendThatCannotBeReachedIsReportedAsABackendFailure()
        {
            RedisCacheStore store = Build(new RedisConnectionException(ConnectionFailureType.UnableToConnect, "down"));

            await Assert.ThrowsAsync<CacheBackendException>(() => store.GetAsync("abc"));
        }

        [Fact]
        public async Task ABackendThatIsTooSlowIsReportedAsABackendFailure()
        {
            RedisCacheStore store = Build(new RedisTimeoutException("too slow", CommandStatus.WaitingInBacklog));

            await Assert.ThrowsAsync<CacheBackendException>(() => store.InvalidateAsync(TimeSpan.Zero));
        }

        // A full Redis refuses the write. Nothing is cached until there is room again,
        // and the request itself is answered by a node.
        [Fact]
        public async Task ABackendWithNoRoomLeftIsReportedAsABackendFailure()
        {
            RedisCacheStore store = Build(
                new RedisServerException("OOM command not allowed when used memory > 'maxmemory'."));

            await Assert.ThrowsAsync<CacheBackendException>(
                () => store.StoreAsync("abc", [1, 2], TimeSpan.FromSeconds(5), 0));
        }

        // A script that Redis rejects is a bug here, not a backend that is having a bad
        // day, so it is not disguised as one.
        [Fact]
        public async Task AnyOtherServerErrorIsNotDisguisedAsABackendFailure()
        {
            RedisCacheStore store = Build(new RedisServerException("ERR unknown command"));

            await Assert.ThrowsAsync<RedisServerException>(() => store.CountAsync());
        }

        // Waiting for a cache that is known to be down is slower than the node the cache
        // was there to avoid, so the call is not attempted at all.
        [Fact]
        public async Task ABackendThatIsNotConnectedIsNotEvenCalled()
        {
            var database = new Mock<IDatabase>(MockBehavior.Strict);
            var redis = new Mock<IConnectionMultiplexer>();
            redis.SetupGet(connection => connection.IsConnected).Returns(false);
            redis.Setup(connection => connection.GetDatabase(It.IsAny<int>(), It.IsAny<object>()))
                .Returns(database.Object);
            var store = new RedisCacheStore(redis.Object, "proxy:cache");

            await Assert.ThrowsAsync<CacheBackendException>(() => store.GetAsync("abc"));

            // A strict mock with no setup would have thrown on any call to the database.
            database.VerifyNoOtherCalls();
        }

        [Fact]
        public void AStoreNeedsAConnectionAndAPrefix()
        {
            var redis = new Mock<IConnectionMultiplexer>();

            Assert.Throws<ArgumentNullException>(() => new RedisCacheStore(null!, "proxy:cache"));
            Assert.Throws<ArgumentException>(() => new RedisCacheStore(redis.Object, "   "));
        }
    }
}
