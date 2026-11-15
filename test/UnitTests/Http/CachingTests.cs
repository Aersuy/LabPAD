using ReverseProxy.Caching;
using ReverseProxy.Pipeline;

namespace UnitTests.Http
{
    public class CacheKeyTests
    {
        [Fact]
        public void QueryParameterOrderIsNotPartOfTheIdentity()
        {
            CacheKey first = CacheKey.Create("/messages", "offset=0&limit=5", "application/json");
            CacheKey second = CacheKey.Create("/messages", "limit=5&offset=0", "application/json");

            Assert.Equal(first, second);
        }

        [Fact]
        public void ALeadingQuestionMarkIsIgnored()
        {
            Assert.Equal(
                CacheKey.Create("/messages", "limit=5", "application/json"),
                CacheKey.Create("/messages", "?limit=5", "application/json"));
        }

        [Fact]
        public void TheAcceptHeaderIsCaseInsensitive()
        {
            Assert.Equal(
                CacheKey.Create("/messages", "", "Application/JSON"),
                CacheKey.Create("/messages", "", "application/json"));
        }

        // A reply negotiated as XML must never answer a request that asked for JSON.
        [Fact]
        public void TheRequestedRepresentationIsPartOfTheIdentity()
        {
            Assert.NotEqual(
                CacheKey.Create("/messages", "", "application/json"),
                CacheKey.Create("/messages", "", "application/xml"));
        }

        [Fact]
        public void DifferentPathsAreDifferentEntries()
        {
            Assert.NotEqual(
                CacheKey.Create("/messages", "", "application/json"),
                CacheKey.Create("/message", "", "application/json"));
        }
    }

    public class CachePolicyTests
    {
        private static ProxyRequest Request(string method, string path) => new()
        {
            Method = method,
            Path = path,
            Query = string.Empty,
            Accept = "application/json",
            ContentType = null,
            Body = [],
        };

        [Theory]
        [InlineData("/messages")]
        [InlineData("/messages/0194f0c0-0000-7000-8000-000000000000")]
        [InlineData("/message")]
        public void SafeReadsOfTheMessageFamilyAreCacheable(string path)
        {
            Assert.True(CachePolicy.IsCacheable(Request("GET", path)));
        }

        // This GET leases deliveries, so serving it from the cache would hand the same
        // message to the receiver twice and never advance the delivery state.
        [Fact]
        public void TheDeliveryPullIsNeverCachedEvenThoughItIsAGet()
        {
            Assert.False(CachePolicy.IsCacheable(Request("GET", "/subscriptions/alice/deliveries")));
        }

        [Theory]
        [InlineData("PUT")]
        [InlineData("POST")]
        [InlineData("DELETE")]
        public void WritesAreNeverCacheable(string method)
        {
            Assert.False(CachePolicy.IsCacheable(Request(method, "/messages/1")));
        }

        [Fact]
        public void TheProxyOwnPathsAreNotCached()
        {
            Assert.False(CachePolicy.IsCacheable(Request("GET", "/health")));
        }
    }

    public class ResponseCacheTests
    {
        private static readonly TimeSpan Ttl = TimeSpan.FromSeconds(5);

        private static ProxyResponse Reply(int statusCode = 200, string body = "first") => new()
        {
            StatusCode = statusCode,
            ContentType = "application/json",
            Body = System.Text.Encoding.UTF8.GetBytes(body),
            UpstreamName = "dw-1",
        };

        private static ResponseCache Build(ManualTimeProvider clock, int maxEntries = 10) =>
            new(Ttl, maxEntries, clock);

        [Fact]
        public void AStoredReplyIsServedAgainAndMarkedAsAHit()
        {
            ResponseCache cache = Build(ManualTimeProvider.AtEpoch());
            CacheKey key = CacheKey.Create("/messages", "", "application/json");
            cache.Store(key, Reply());

            Assert.True(cache.TryGet(key, out ProxyResponse? hit));
            Assert.True(hit!.FromCache);
            Assert.Equal("first", System.Text.Encoding.UTF8.GetString(hit.Body));
        }

        [Fact]
        public void AnUnknownKeyIsAMiss()
        {
            ResponseCache cache = Build(ManualTimeProvider.AtEpoch());

            Assert.False(cache.TryGet(CacheKey.Create("/messages", "", "application/json"), out ProxyResponse? miss));
            Assert.Null(miss);
        }

        [Fact]
        public void AnEntryIsStillServedJustBeforeItsTtlExpires()
        {
            ManualTimeProvider clock = ManualTimeProvider.AtEpoch();
            ResponseCache cache = Build(clock);
            CacheKey key = CacheKey.Create("/messages", "", "application/json");
            cache.Store(key, Reply());

            clock.Advance(Ttl - TimeSpan.FromMilliseconds(1));

            Assert.True(cache.TryGet(key, out _));
        }

        // The temporary nature of the cache is what keeps a stale reply from being sent.
        [Fact]
        public void AnExpiredEntryIsDroppedInsteadOfBeingServed()
        {
            ManualTimeProvider clock = ManualTimeProvider.AtEpoch();
            ResponseCache cache = Build(clock);
            CacheKey key = CacheKey.Create("/messages", "", "application/json");
            cache.Store(key, Reply());

            clock.Advance(Ttl);

            Assert.False(cache.TryGet(key, out _));
            Assert.Equal(0, cache.Count);
        }

        [Fact]
        public void InvalidationDropsTheEntriesUnderThePrefixAndReportsHowMany()
        {
            ResponseCache cache = Build(ManualTimeProvider.AtEpoch());
            cache.Store(CacheKey.Create("/messages", "", "application/json"), Reply());
            cache.Store(CacheKey.Create("/messages/1", "", "application/json"), Reply());
            cache.Store(CacheKey.Create("/health", "", "application/json"), Reply());

            int dropped = cache.Invalidate("/message");

            Assert.Equal(2, dropped);
            Assert.Equal(1, cache.Count);
        }

        [Fact]
        public void InvalidatingAPrefixWithNoEntriesDropsNothing()
        {
            ResponseCache cache = Build(ManualTimeProvider.AtEpoch());
            cache.Store(CacheKey.Create("/messages", "", "application/json"), Reply());

            Assert.Equal(0, cache.Invalidate("/subscriptions"));
        }

        // A GET that started before a PUT must not put the old reply back after the
        // PUT invalidated: the reply carries the generation it was read under.
        [Fact]
        public void AReplyReadBeforeAnInvalidationIsNotStored()
        {
            ResponseCache cache = Build(ManualTimeProvider.AtEpoch());
            CacheKey key = CacheKey.Create("/messages", "", "application/json");
            long readStartedAt = cache.Generation;

            cache.Invalidate("/message");

            Assert.False(cache.Store(key, Reply(body: "old"), readStartedAt));
            Assert.False(cache.TryGet(key, out _));
        }

        [Fact]
        public void AReplyReadWithNoInvalidationInBetweenIsStored()
        {
            ResponseCache cache = Build(ManualTimeProvider.AtEpoch());
            CacheKey key = CacheKey.Create("/messages", "", "application/json");
            long readStartedAt = cache.Generation;

            Assert.True(cache.Store(key, Reply(), readStartedAt));
            Assert.True(cache.TryGet(key, out _));
        }

        // A write whose outcome is unknown may still be applied later, so nothing is
        // stored for the hold off period, and storing resumes once it has passed.
        [Fact]
        public void AnUncertainWriteHoldsOffStoringForTheGivenPeriod()
        {
            ManualTimeProvider clock = ManualTimeProvider.AtEpoch();
            ResponseCache cache = Build(clock);
            CacheKey key = CacheKey.Create("/messages", "", "application/json");

            cache.Invalidate("/message", Ttl);

            Assert.False(cache.Store(key, Reply()));
            clock.Advance(Ttl);
            Assert.True(cache.Store(key, Reply()));
        }

        [Fact]
        public void ALaterHoldOffNeverShortensAnEarlierLongerOne()
        {
            ManualTimeProvider clock = ManualTimeProvider.AtEpoch();
            ResponseCache cache = Build(clock);
            CacheKey key = CacheKey.Create("/messages", "", "application/json");

            cache.Invalidate("/message", TimeSpan.FromSeconds(5));
            cache.Invalidate("/message", TimeSpan.FromSeconds(1));
            clock.Advance(TimeSpan.FromSeconds(2));

            Assert.False(cache.Store(key, Reply()));
        }

        [Fact]
        public void StoringTheSameKeyTwiceReplacesTheReply()
        {
            ResponseCache cache = Build(ManualTimeProvider.AtEpoch());
            CacheKey key = CacheKey.Create("/messages", "", "application/json");

            cache.Store(key, Reply(body: "first"));
            cache.Store(key, Reply(body: "second"));

            Assert.True(cache.TryGet(key, out ProxyResponse? hit));
            Assert.Equal("second", System.Text.Encoding.UTF8.GetString(hit!.Body));
            Assert.Equal(1, cache.Count);
        }

        [Fact]
        public void TheCacheNeverGrowsPastItsLimit()
        {
            ResponseCache cache = Build(ManualTimeProvider.AtEpoch(), maxEntries: 2);

            for (int index = 0; index < 5; index++)
            {
                cache.Store(CacheKey.Create($"/messages/{index}", "", "application/json"), Reply());
            }

            Assert.Equal(2, cache.Count);
        }

        [Theory]
        [InlineData(0)]
        [InlineData(-1)]
        public void ATtlThatIsNotPositive_IsRejected(int seconds)
        {
            Assert.Throws<ArgumentOutOfRangeException>(
                () => new ResponseCache(TimeSpan.FromSeconds(seconds), 10, TimeProvider.System));
        }
    }
}
