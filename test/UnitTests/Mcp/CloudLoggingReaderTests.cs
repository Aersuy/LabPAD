using System.Net;
using System.Text;
using WarehouseMcp.Logs;

namespace UnitTests.Mcp
{
    // The Cloud Logging reader against a stub of the two endpoints it calls: the VM
    // metadata server (token) and logging.googleapis.com (entries:list).
    public class CloudLoggingReaderTests
    {
        private sealed class StubGoogle : HttpMessageHandler
        {
            public List<HttpRequestMessage> Requests { get; } = new();
            public List<string> Bodies { get; } = new();
            public int TokenCalls { get; private set; }
            public string Entries { get; set; } = "{}";

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            {
                Requests.Add(request);
                Bodies.Add(request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(ct));
                string json = request.RequestUri!.Host == "metadata.google.internal"
                    ? Token()
                    : Entries;
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(json, Encoding.UTF8, "application/json"),
                };
            }

            private string Token()
            {
                TokenCalls++;
                return "{\"access_token\":\"tok\",\"expires_in\":3600}";
            }
        }

        private static readonly DateTimeOffset Now = new(2026, 12, 4, 10, 0, 0, TimeSpan.Zero);

        private sealed class FixedClock : TimeProvider
        {
            public override DateTimeOffset GetUtcNow() => Now;
        }

        [Fact]
        public void TheFilterSelectsTheContainerAndTheWindow()
        {
            string filter = CloudLoggingReader.BuildFilter("labpad-1", "dw-2", Now.AddMinutes(-15), null);

            Assert.Contains("logName=\"projects/labpad-1/logs/gcplogs-docker-driver\"", filter);
            Assert.Contains("jsonPayload.container.name=\"/dw-2\"", filter);
            Assert.Contains("timestamp>=\"2026-12-04T09:45:00.000Z\"", filter);
            Assert.DoesNotContain("jsonPayload.message", filter);
        }

        // The text is quoted in the query: a quote in it must not end the term early.
        [Fact]
        public void TheSearchedTextCannotBreakOutOfTheQuery()
        {
            string filter = CloudLoggingReader.BuildFilter("p", "proxy", Now, "Error\" OR logName:\"x");

            Assert.EndsWith("AND jsonPayload.message:\"Error OR logName:x\"", filter);
        }

        [Fact]
        public async Task LinesComeBackOldestFirstWithTheVmToken()
        {
            var google = new StubGoogle
            {
                Entries = """
                {"entries":[
                  {"timestamp":"2026-12-04T09:59:00Z","jsonPayload":{"container":{"name":"/dw-1"},"message":"second\n"}},
                  {"timestamp":"2026-12-04T09:58:00Z","jsonPayload":{"container":{"name":"/dw-1"},"message":"first"}}
                ]}
                """,
            };
            var reader = new CloudLoggingReader(new HttpClient(google), "labpad-1", new FixedClock());

            IReadOnlyList<LogLine> lines = await reader.ReadRecentAsync("dw-1", TimeSpan.FromMinutes(15), null, 50, default);

            Assert.Equal(["first", "second"], lines.Select(l => l.Message));
            HttpRequestMessage list = google.Requests.Single(r => r.RequestUri!.Host == "logging.googleapis.com");
            Assert.Equal("Bearer tok", list.Headers.Authorization!.ToString());
            Assert.Contains("\"orderBy\":\"timestamp desc\"", google.Bodies[google.Requests.IndexOf(list)]);
            Assert.Equal("Google", google.Requests.First().Headers.GetValues("Metadata-Flavor").Single());
        }

        [Fact]
        public async Task TheTokenIsReusedUntilItExpires()
        {
            var google = new StubGoogle();
            var reader = new CloudLoggingReader(new HttpClient(google), "p", new FixedClock());

            await reader.ReadRecentAsync("proxy", TimeSpan.FromMinutes(1), null, 5, default);
            await reader.ReadRecentAsync("proxy", TimeSpan.FromMinutes(1), null, 5, default);

            Assert.Equal(1, google.TokenCalls);
        }

        [Fact]
        public async Task NoEntriesIsAnEmptyList()
        {
            var reader = new CloudLoggingReader(new HttpClient(new StubGoogle()), "p", new FixedClock());

            Assert.Empty(await reader.ReadRecentAsync("mcp", TimeSpan.FromMinutes(5), "x", 5, default));
        }
    }
}
