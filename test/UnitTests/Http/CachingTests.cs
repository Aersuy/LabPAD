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

        // The name of the entry in the store: two requests for the same thing have to
        // find each other's reply, whichever proxy instance stored it.
        [Fact]
        public void TheSameIdentityAlwaysHasTheSameStableId()
        {
            Assert.Equal(
                CacheKey.Create("/messages", "offset=0&limit=5", "application/json").StableId,
                CacheKey.Create("/messages", "limit=5&offset=0", "Application/JSON").StableId);
        }

        [Fact]
        public void DifferentIdentitiesHaveDifferentStableIds()
        {
            Assert.NotEqual(
                CacheKey.Create("/messages", "", "application/json").StableId,
                CacheKey.Create("/messages", "", "application/xml").StableId);
        }

        // Whatever the client sent, the entry name is safe to use as a key.
        [Fact]
        public void AStableIdIsHexadecimalWhateverThePathContains()
        {
            string id = CacheKey.Create("/messages/{a b}:\n*", "", "application/json").StableId;

            Assert.Equal(64, id.Length);
            Assert.All(id, character => Assert.Contains(character, "0123456789abcdef"));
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

        private static ResponseCache Build(ManualTimeProvider clock, bool enabled = true) =>
            new(new FakeCacheStore(clock), Ttl, enabled);

        private static CacheKey Key(string path = "/messages") => CacheKey.Create(path, "", "application/json");

        // The flow of the forwarder: the generation is read by the lookup that missed
        // and handed back to the store.
        private static async Task<bool> StoreAsync(ResponseCache cache, CacheKey key, ProxyResponse reply)
        {
            CacheLookup lookup = await cache.LookupAsync(key);
            return await cache.StoreAsync(key, reply, lookup.Generation);
        }

        [Fact]
        public async Task AStoredReplyIsServedAgainAndMarkedAsAHit()
        {
            ResponseCache cache = Build(ManualTimeProvider.AtEpoch());
            await StoreAsync(cache, Key(), Reply());

            CacheLookup lookup = await cache.LookupAsync(Key());

            Assert.NotNull(lookup.Hit);
            Assert.True(lookup.Hit!.FromCache);
            Assert.Equal("first", System.Text.Encoding.UTF8.GetString(lookup.Hit.Body));
            Assert.Equal("dw-1", lookup.Hit.UpstreamName);
        }

        [Fact]
        public async Task AnUnknownKeyIsAMiss()
        {
            ResponseCache cache = Build(ManualTimeProvider.AtEpoch());

            Assert.Null((await cache.LookupAsync(Key())).Hit);
        }

        [Fact]
        public async Task AnEntryIsStillServedJustBeforeItsTtlExpires()
        {
            ManualTimeProvider clock = ManualTimeProvider.AtEpoch();
            ResponseCache cache = Build(clock);
            await StoreAsync(cache, Key(), Reply());

            clock.Advance(Ttl - TimeSpan.FromMilliseconds(1));

            Assert.NotNull((await cache.LookupAsync(Key())).Hit);
        }

        // The temporary nature of the cache is what keeps a stale reply from being sent.
        [Fact]
        public async Task AnExpiredEntryIsDroppedInsteadOfBeingServed()
        {
            ManualTimeProvider clock = ManualTimeProvider.AtEpoch();
            ResponseCache cache = Build(clock);
            await StoreAsync(cache, Key(), Reply());

            clock.Advance(Ttl);

            Assert.Null((await cache.LookupAsync(Key())).Hit);
            Assert.Equal(0, await cache.CountAsync());
        }

        // Every cacheable path is under one invalidation family (see CachePolicy), so a
        // write makes the whole cache stale; the count is what the metrics report.
        [Fact]
        public async Task InvalidationDropsEveryEntryAndReportsHowMany()
        {
            ResponseCache cache = Build(ManualTimeProvider.AtEpoch());
            await StoreAsync(cache, Key("/messages"), Reply());
            await StoreAsync(cache, Key("/messages/1"), Reply());

            int dropped = await cache.InvalidateAsync(TimeSpan.Zero);

            Assert.Equal(2, dropped);
            Assert.Equal(0, await cache.CountAsync());
        }

        [Fact]
        public async Task InvalidatingAnEmptyCacheDropsNothing()
        {
            ResponseCache cache = Build(ManualTimeProvider.AtEpoch());

            Assert.Equal(0, await cache.InvalidateAsync(TimeSpan.Zero));
        }

        // A GET that started before a PUT must not put the old reply back after the
        // PUT invalidated: the reply carries the generation it was read under.
        [Fact]
        public async Task AReplyReadBeforeAnInvalidationIsNotStored()
        {
            ResponseCache cache = Build(ManualTimeProvider.AtEpoch());
            long readStartedAt = (await cache.LookupAsync(Key())).Generation;

            await cache.InvalidateAsync(TimeSpan.Zero);

            Assert.False(await cache.StoreAsync(Key(), Reply(body: "old"), readStartedAt));
            Assert.Null((await cache.LookupAsync(Key())).Hit);
        }

        [Fact]
        public async Task AReplyReadWithNoInvalidationInBetweenIsStored()
        {
            ResponseCache cache = Build(ManualTimeProvider.AtEpoch());
            long readStartedAt = (await cache.LookupAsync(Key())).Generation;

            Assert.True(await cache.StoreAsync(Key(), Reply(), readStartedAt));
            Assert.NotNull((await cache.LookupAsync(Key())).Hit);
        }

        // Nothing was read under a known generation, so nothing may be stored: the
        // cache is off, or its backend did not answer the lookup.
        [Fact]
        public async Task AReplyWithNoObservedGenerationIsNotStored()
        {
            ResponseCache cache = Build(ManualTimeProvider.AtEpoch());

            Assert.False(await cache.StoreAsync(Key(), Reply(), ResponseCache.UnknownGeneration));
        }

        // A write whose outcome is unknown may still be applied later, so nothing is
        // stored for the hold off period, and storing resumes once it has passed.
        [Fact]
        public async Task AnUncertainWriteHoldsOffStoringForTheGivenPeriod()
        {
            ManualTimeProvider clock = ManualTimeProvider.AtEpoch();
            ResponseCache cache = Build(clock);

            await cache.InvalidateAsync(Ttl);

            Assert.False(await StoreAsync(cache, Key(), Reply()));
            clock.Advance(Ttl);
            Assert.True(await StoreAsync(cache, Key(), Reply()));
        }

        [Fact]
        public async Task ALaterHoldOffNeverShortensAnEarlierLongerOne()
        {
            ManualTimeProvider clock = ManualTimeProvider.AtEpoch();
            ResponseCache cache = Build(clock);

            await cache.InvalidateAsync(TimeSpan.FromSeconds(5));
            await cache.InvalidateAsync(TimeSpan.FromSeconds(1));
            clock.Advance(TimeSpan.FromSeconds(2));

            Assert.False(await StoreAsync(cache, Key(), Reply()));
        }

        [Fact]
        public async Task StoringTheSameKeyTwiceReplacesTheReply()
        {
            ResponseCache cache = Build(ManualTimeProvider.AtEpoch());

            await StoreAsync(cache, Key(), Reply(body: "first"));
            await StoreAsync(cache, Key(), Reply(body: "second"));

            CacheLookup lookup = await cache.LookupAsync(Key());
            Assert.Equal("second", System.Text.Encoding.UTF8.GetString(lookup.Hit!.Body));
            Assert.Equal(1, await cache.CountAsync());
        }

        [Fact]
        public async Task ACacheThatIsOffNeitherServesNorStores()
        {
            ResponseCache cache = Build(ManualTimeProvider.AtEpoch(), enabled: false);

            Assert.False(await StoreAsync(cache, Key(), Reply()));
            Assert.Null((await cache.LookupAsync(Key())).Hit);
        }

        // The entries are shared, so leaving them behind would let another instance
        // serve them after this one was switched off.
        [Fact]
        public async Task SwitchingTheCacheOffDropsWhatItHolds()
        {
            ResponseCache cache = Build(ManualTimeProvider.AtEpoch());
            await StoreAsync(cache, Key(), Reply());

            await cache.SetEnabledAsync(false);
            await cache.SetEnabledAsync(true);

            Assert.True(cache.Enabled);
            Assert.Equal(0, await cache.CountAsync());
            Assert.Null((await cache.LookupAsync(Key())).Hit);
        }

        // The cache is an optimization, so a backend that is down is reported as such
        // instead of being hidden behind an empty answer.
        [Fact]
        public async Task ABackendThatIsDownIsReportedAndNotHidden()
        {
            var store = new FakeCacheStore(ManualTimeProvider.AtEpoch()) { IsFailing = true };
            var cache = new ResponseCache(store, Ttl, enabled: true);

            await Assert.ThrowsAsync<CacheBackendException>(() => cache.LookupAsync(Key()));
            await Assert.ThrowsAsync<CacheBackendException>(() => cache.InvalidateAsync(TimeSpan.Zero));
        }

        [Theory]
        [InlineData(0)]
        [InlineData(-1)]
        public void ATtlThatIsNotPositive_IsRejected(int seconds)
        {
            Assert.Throws<ArgumentOutOfRangeException>(
                () => new ResponseCache(
                    new FakeCacheStore(ManualTimeProvider.AtEpoch()),
                    TimeSpan.FromSeconds(seconds),
                    enabled: true));
        }
    }

    public class ResponseCacheCodecTests
    {
        private static readonly byte[] JsonBody = System.Text.Encoding.UTF8.GetBytes("{\"total\":1}");

        private static ProxyResponse Reply(string? contentType = "application/json", byte[]? body = null) => new()
        {
            StatusCode = 200,
            ContentType = contentType,
            Body = body ?? JsonBody,
            UpstreamName = "dw-2",
        };

        [Fact]
        public void ARoundTripKeepsEverythingTheReplyNeeds()
        {
            ProxyResponse decoded = ResponseCacheCodec.Decode(ResponseCacheCodec.Encode(Reply()))!;

            Assert.Equal(200, decoded.StatusCode);
            Assert.Equal("application/json", decoded.ContentType);
            Assert.Equal("dw-2", decoded.UpstreamName);
            Assert.Equal(JsonBody, decoded.Body);
            Assert.False(decoded.FromCache);
        }

        [Fact]
        public void AReplyWithoutAContentTypeSurvives()
        {
            ProxyResponse decoded = ResponseCacheCodec.Decode(ResponseCacheCodec.Encode(Reply(contentType: null)))!;

            Assert.Null(decoded.ContentType);
        }

        [Fact]
        public void AnEmptyBodySurvives()
        {
            ProxyResponse decoded = ResponseCacheCodec.Decode(ResponseCacheCodec.Encode(Reply(body: [])))!;

            Assert.Empty(decoded.Body);
        }

        // The body is bytes, not text: a reply is cached as it came off the wire.
        [Fact]
        public void BytesThatAreNotTextSurvive()
        {
            byte[] body = [0x00, 0xFF, 0x80, 0x01];

            ProxyResponse decoded = ResponseCacheCodec.Decode(ResponseCacheCodec.Encode(Reply(body: body)))!;

            Assert.Equal(body, decoded.Body);
        }

        [Fact]
        public void ATruncatedPayloadIsAMissRatherThanAnException()
        {
            byte[] payload = ResponseCacheCodec.Encode(Reply());

            Assert.Null(ResponseCacheCodec.Decode(payload[..(payload.Length - 4)]));
        }

        // What another version of the proxy wrote cannot be read as this one's format.
        [Fact]
        public void APayloadOfAnotherVersionIsAMiss()
        {
            byte[] payload = ResponseCacheCodec.Encode(Reply());
            payload[0] = 99;

            Assert.Null(ResponseCacheCodec.Decode(payload));
        }

        [Fact]
        public void NothingStoredIsAMiss()
        {
            Assert.Null(ResponseCacheCodec.Decode(null));
            Assert.Null(ResponseCacheCodec.Decode([]));
        }
    }
}
