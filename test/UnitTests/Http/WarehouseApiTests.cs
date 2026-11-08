using http_contracts.Client;
using http_contracts.Contracts;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;

namespace UnitTests.Http
{
    // The warehouse node over HTTP: the same functionality as the broker of parts 1
    // and 2 (publish with deduplication, durable subscriptions, delivery with
    // ack/nack/dead letter), expressed with HTTP methods.
    public class WarehouseApiTests
    {
        private static MessageResource NewMessage(string subject, string content, string? messageId = null) => new()
        {
            MessageId = messageId ?? Guid.CreateVersion7().ToString(),
            SenderId = Guid.CreateVersion7().ToString(),
            TimeStamp = DateTime.UtcNow,
            Version = 1,
            Subjects = [subject],
            Content = content,
        };

        [Fact]
        public async Task PuttingANewMessageCreatesItAndNamesItsLocation()
        {
            await using WarehouseServerFixture warehouse = await WarehouseServerFixture.StartAsync();
            MessageResource message = NewMessage("news", "hello");

            HttpResponseMessage reply = await warehouse.Client.PutAsJsonAsync($"/messages/{message.MessageId}", message);

            Assert.Equal(HttpStatusCode.Created, reply.StatusCode);
            StoreResultResource? stored = await reply.Content.ReadFromJsonAsync<StoreResultResource>();
            Assert.False(stored!.Duplicate);
            Assert.Equal(message.MessageId, stored.MessageId);
        }

        // PUT is idempotent on the message id: the second one is reported, not stored.
        [Fact]
        public async Task PuttingTheSameMessageTwiceReportsADuplicate()
        {
            await using WarehouseServerFixture warehouse = await WarehouseServerFixture.StartAsync();
            MessageResource message = NewMessage("news", "hello");
            WarehouseClient client = warehouse.TypedClient();

            StoreResultResource first = await client.PutMessageAsync(message, default);
            StoreResultResource second = await client.PutMessageAsync(message, default);

            Assert.False(first.Duplicate);
            Assert.True(second.Duplicate);
        }

        [Fact]
        public async Task AStoredMessageCanBeReadBackById()
        {
            await using WarehouseServerFixture warehouse = await WarehouseServerFixture.StartAsync();
            MessageResource message = NewMessage("news", "hello");
            WarehouseClient client = warehouse.TypedClient();
            await client.PutMessageAsync(message, default);

            MessageResource? read = await client.GetMessageAsync(Guid.Parse(message.MessageId), default);

            Assert.NotNull(read);
            Assert.Equal("hello", read!.Content);
            Assert.Equal(["news"], read.Subjects);
        }

        // The shape used by the lab examples: the id in the query string.
        [Fact]
        public async Task AStoredMessageCanAlsoBeReadWithTheIdInTheQueryString()
        {
            await using WarehouseServerFixture warehouse = await WarehouseServerFixture.StartAsync();
            MessageResource message = NewMessage("news", "hello");
            await warehouse.TypedClient().PutMessageAsync(message, default);

            HttpResponseMessage reply = await warehouse.Client.GetAsync($"/message?id={message.MessageId}");

            Assert.Equal(HttpStatusCode.OK, reply.StatusCode);
            MessageResource? read = await reply.Content.ReadFromJsonAsync<MessageResource>();
            Assert.Equal("hello", read!.Content);
        }

        [Fact]
        public async Task AMessageThatWasNeverStoredIsReportedAsMissing()
        {
            await using WarehouseServerFixture warehouse = await WarehouseServerFixture.StartAsync();

            HttpResponseMessage reply = await warehouse.Client.GetAsync($"/messages/{Guid.CreateVersion7()}");

            Assert.Equal(HttpStatusCode.NotFound, reply.StatusCode);
        }

        [Fact]
        public async Task AMissingMessageIsNullForTheTypedClient()
        {
            await using WarehouseServerFixture warehouse = await WarehouseServerFixture.StartAsync();

            Assert.Null(await warehouse.TypedClient().GetMessageAsync(Guid.CreateVersion7(), default));
        }

        [Fact]
        public async Task TheCollectionIsPagedWithOffsetAndLimit()
        {
            await using WarehouseServerFixture warehouse = await WarehouseServerFixture.StartAsync();
            WarehouseClient client = warehouse.TypedClient();
            for (int index = 0; index < 5; index++)
            {
                await client.PutMessageAsync(NewMessage("news", $"message {index}"), default);
            }

            MessagePageResource page = await client.GetMessagesAsync("news", offset: 1, limit: 2, default);

            Assert.Equal(5, page.Total);
            Assert.Equal(1, page.Offset);
            Assert.Equal(2, page.Items.Count);
        }

        [Fact]
        public async Task PagingOverTheWholeCollectionVisitsEveryMessageOnce()
        {
            await using WarehouseServerFixture warehouse = await WarehouseServerFixture.StartAsync();
            WarehouseClient client = warehouse.TypedClient();
            for (int index = 0; index < 5; index++)
            {
                await client.PutMessageAsync(NewMessage("news", $"message {index}"), default);
            }

            MessagePageResource first = await client.GetMessagesAsync("news", 0, 3, default);
            MessagePageResource second = await client.GetMessagesAsync("news", 3, 3, default);

            string[] ids = [.. first.Items.Concat(second.Items).Select(item => item.MessageId)];
            Assert.Equal(5, ids.Length);
            Assert.Equal(5, ids.Distinct().Count());
        }

        [Fact]
        public async Task TheCollectionCanBeFilteredBySubject()
        {
            await using WarehouseServerFixture warehouse = await WarehouseServerFixture.StartAsync();
            WarehouseClient client = warehouse.TypedClient();
            await client.PutMessageAsync(NewMessage("news", "a"), default);
            await client.PutMessageAsync(NewMessage("sport", "b"), default);

            MessagePageResource page = await client.GetMessagesAsync("sport", 0, 10, default);

            Assert.Equal(1, page.Total);
            Assert.Equal("b", page.Items[0].Content);
        }

        [Fact]
        public async Task WithoutASubjectTheWholeCollectionIsReturned()
        {
            await using WarehouseServerFixture warehouse = await WarehouseServerFixture.StartAsync();
            WarehouseClient client = warehouse.TypedClient();
            await client.PutMessageAsync(NewMessage("news", "a"), default);
            await client.PutMessageAsync(NewMessage("sport", "b"), default);

            Assert.Equal(2, (await client.GetMessagesAsync(null, 0, 10, default)).Total);
        }

        [Theory]
        [InlineData("offset=-1")]
        [InlineData("limit=0")]
        [InlineData("limit=101")]
        public async Task AnOutOfRangePageRequestIsRejected(string query)
        {
            await using WarehouseServerFixture warehouse = await WarehouseServerFixture.StartAsync();

            HttpResponseMessage reply = await warehouse.Client.GetAsync($"/messages?{query}");

            Assert.Equal(HttpStatusCode.BadRequest, reply.StatusCode);
        }

        [Fact]
        public async Task AMessageThatFailsValidationIsRejectedWithAnError()
        {
            await using WarehouseServerFixture warehouse = await WarehouseServerFixture.StartAsync();
            MessageResource message = NewMessage("news", "hello");
            message.Subjects = [];

            HttpResponseMessage reply = await warehouse.Client.PutAsJsonAsync($"/messages/{message.MessageId}", message);

            Assert.Equal(HttpStatusCode.BadRequest, reply.StatusCode);
            ErrorResource? error = await reply.Content.ReadFromJsonAsync<ErrorResource>();
            Assert.Equal("InvalidRequest", error!.Error);
        }

        [Fact]
        public async Task AMessageIdThatIsNotAGuidIsRejected()
        {
            await using WarehouseServerFixture warehouse = await WarehouseServerFixture.StartAsync();

            HttpResponseMessage reply = await warehouse.Client.PutAsJsonAsync(
                "/messages/not-a-guid", NewMessage("news", "hello"));

            Assert.Equal(HttpStatusCode.BadRequest, reply.StatusCode);
        }

        [Fact]
        public async Task TheNodeReportsItsHealth()
        {
            await using WarehouseServerFixture warehouse = await WarehouseServerFixture.StartAsync("dw-9");

            HealthResource? health = await warehouse.Client.GetFromJsonAsync<HealthResource>("/health");

            Assert.Equal("dw-9", health!.Node);
            Assert.Equal("ok", health.Status);
            Assert.False(health.FaultActive);
        }
    }

    // The client chooses the representation, with the Accept header or with ?format=.
    public class WarehouseFormatTests
    {
        private static MessageResource NewMessage() => new()
        {
            MessageId = Guid.CreateVersion7().ToString(),
            SenderId = Guid.CreateVersion7().ToString(),
            TimeStamp = DateTime.UtcNow,
            Version = 1,
            Subjects = ["news"],
            Content = "hello",
        };

        [Fact]
        public async Task TheAcceptHeaderSelectsXml()
        {
            await using WarehouseServerFixture warehouse = await WarehouseServerFixture.StartAsync();
            MessageResource message = NewMessage();
            await warehouse.TypedClient().PutMessageAsync(message, default);

            var request = new HttpRequestMessage(HttpMethod.Get, $"/messages/{message.MessageId}");
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/xml"));
            HttpResponseMessage reply = await warehouse.Client.SendAsync(request);

            Assert.Equal("application/xml", reply.Content.Headers.ContentType!.MediaType);
            Assert.Contains("<Content>hello</Content>", await reply.Content.ReadAsStringAsync());
        }

        [Fact]
        public async Task TheQueryStringOverridesTheAcceptHeader()
        {
            await using WarehouseServerFixture warehouse = await WarehouseServerFixture.StartAsync();
            MessageResource message = NewMessage();
            await warehouse.TypedClient().PutMessageAsync(message, default);

            HttpResponseMessage reply = await warehouse.Client.GetAsync($"/messages/{message.MessageId}?format=xml");

            Assert.Equal("application/xml", reply.Content.Headers.ContentType!.MediaType);
        }

        [Fact]
        public async Task JsonIsTheDefaultRepresentation()
        {
            await using WarehouseServerFixture warehouse = await WarehouseServerFixture.StartAsync();
            MessageResource message = NewMessage();
            await warehouse.TypedClient().PutMessageAsync(message, default);

            HttpResponseMessage reply = await warehouse.Client.GetAsync($"/messages/{message.MessageId}");

            Assert.Equal("application/json", reply.Content.Headers.ContentType!.MediaType);
        }

        // The whole round trip in XML: the client sends and reads XML throughout.
        [Fact]
        public async Task AClientCanWorkEntirelyInXml()
        {
            await using WarehouseServerFixture warehouse = await WarehouseServerFixture.StartAsync();
            WarehouseClient client = warehouse.TypedClient(WarehouseFormat.Xml);
            MessageResource message = NewMessage();

            StoreResultResource stored = await client.PutMessageAsync(message, default);
            MessageResource? read = await client.GetMessageAsync(Guid.Parse(message.MessageId), default);
            MessagePageResource page = await client.GetMessagesAsync("news", 0, 10, default);

            Assert.False(stored.Duplicate);
            Assert.Equal("hello", read!.Content);
            Assert.Equal(1, page.Total);
        }

        [Fact]
        public async Task AnUnsupportedRepresentationIsRefused()
        {
            await using WarehouseServerFixture warehouse = await WarehouseServerFixture.StartAsync();

            var request = new HttpRequestMessage(HttpMethod.Get, "/messages");
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/yaml"));
            HttpResponseMessage reply = await warehouse.Client.SendAsync(request);

            Assert.Equal(HttpStatusCode.NotAcceptable, reply.StatusCode);
        }
    }
}
