using ReverseProxy.Pipeline;

namespace UnitTests.Http
{
    public class RetryPolicyTests
    {
        private static ProxyRequest Request(string method, string path, string query = "") => new()
        {
            Method = method,
            Path = path,
            Query = query,
            Accept = "application/json",
            ContentType = null,
            Body = [],
        };

        [Theory]
        [InlineData("GET", "/messages", "")]
        [InlineData("GET", "/health", "")]
        [InlineData("PUT", "/messages/1", "")]
        [InlineData("POST", "/subscriptions/alice/deliveries/1/ack", "")]
        [InlineData("PUT", "/subscriptions/alice", "")]
        public void ReadsAndIdempotentWritesAreSafeToReplay(string method, string path, string query)
        {
            Assert.True(RetryPolicy.IsReplaySafe(Request(method, path, query)));
        }

        [Theory]
        [InlineData("/subscriptions/alice/deliveries", "")]
        [InlineData("/subscriptions/alice/deliveries", "limit=5")]
        [InlineData("/subscriptions/alice/deliveries/", "limit=5")]
        [InlineData("/Subscriptions/alice/Deliveries", "pullId=")]
        public void ADeliveryPullWithoutAPullIdIsNotSafeToReplay(string path, string query)
        {
            Assert.False(RetryPolicy.IsReplaySafe(Request("GET", path, query)));
        }

        [Theory]
        [InlineData("pullId=0194f0c0-0000-7000-8000-0000000000aa")]
        [InlineData("limit=5&pullId=0194f0c0-0000-7000-8000-0000000000aa")]
        [InlineData("?PULLID=0194f0c0-0000-7000-8000-0000000000aa&limit=5")]
        public void ADeliveryPullWithAPullIdIsSafeToReplay(string query)
        {
            Assert.True(RetryPolicy.IsReplaySafe(Request("GET", "/subscriptions/alice/deliveries", query)));
        }

        [Fact]
        public void TheDeliveryStatusOfAMessageIsNotAPull()
        {
            Assert.False(RetryPolicy.IsDeliveryPull(Request("GET", "/messages/1/deliveries")));
        }
    }
}
