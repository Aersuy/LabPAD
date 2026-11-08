using http_contracts.Client;
using http_contracts.Configuration;
using http_contracts.Contracts;
using http_contracts.Mapping;
using shared.Models;

namespace UnitTests.Http
{
    public class MessageResourceMapperTests
    {
        private static readonly Guid Id = Guid.Parse("0194f0c0-0000-7000-8000-000000000001");

        private static MessageResource Valid() => new()
        {
            MessageId = Id.ToString(),
            SenderId = Guid.Parse("0194f0c0-0000-7000-8000-000000000002").ToString(),
            TimeStamp = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc),
            Version = 1,
            Subjects = ["news"],
            Content = "hello",
        };

        [Fact]
        public void AValidResourceBecomesAnEnvelope()
        {
            MessageEnvelope envelope = MessageResourceMapper.ToEnvelope(Valid(), Id);

            Assert.Equal(Id, envelope.MessageId);
            Assert.Equal(["news"], envelope.Subject);
            Assert.Equal(1, envelope.Version);
        }

        [Fact]
        public void TheEnvelopeRoundTripsBackToTheSameResource()
        {
            MessageResource original = Valid();

            MessageResource roundTripped = MessageResourceMapper.ToResource(
                MessageResourceMapper.ToEnvelope(original, Id));

            Assert.Equal(original.MessageId, roundTripped.MessageId);
            Assert.Equal(original.SenderId, roundTripped.SenderId);
            Assert.Equal(original.Content, roundTripped.Content);
            Assert.Equal(original.Subjects, roundTripped.Subjects);
            Assert.Equal(original.TimeStamp, roundTripped.TimeStamp);
        }

        // The URI owns the identity; a body that disagrees is a client bug.
        [Fact]
        public void ABodyIdThatContradictsTheUriIsRejected()
        {
            MessageResource message = Valid();
            message.MessageId = Guid.NewGuid().ToString();

            Assert.Throws<InvalidDataException>(() => MessageResourceMapper.ToEnvelope(message, Id));
        }

        [Fact]
        public void AnOmittedBodyIdIsTakenFromTheUri()
        {
            MessageResource message = Valid();
            message.MessageId = string.Empty;

            Assert.Equal(Id, MessageResourceMapper.ToEnvelope(message, Id).MessageId);
        }

        [Fact]
        public void AMissingBodyIsRejected()
        {
            Assert.Throws<InvalidDataException>(() => MessageResourceMapper.ToEnvelope(null, Id));
        }

        [Fact]
        public void AnInvalidSenderIsRejected()
        {
            MessageResource message = Valid();
            message.SenderId = "not-a-guid";

            Assert.Throws<InvalidDataException>(() => MessageResourceMapper.ToEnvelope(message, Id));
        }

        [Fact]
        public void AnEmptyGuidIsNotAnIdentity()
        {
            Assert.Throws<InvalidDataException>(() => MessageResourceMapper.ParseId(Guid.Empty.ToString(), "id"));
        }

        [Fact]
        public void AMissingTimeStampIsRejected()
        {
            MessageResource message = Valid();
            message.TimeStamp = default;

            Assert.Throws<InvalidDataException>(() => MessageResourceMapper.ToEnvelope(message, Id));
        }

        [Fact]
        public void AtLeastOneSubjectIsRequired()
        {
            MessageResource message = Valid();
            message.Subjects = [];

            Assert.Throws<InvalidDataException>(() => MessageResourceMapper.ToEnvelope(message, Id));
        }

        [Fact]
        public void BlankSubjectsAreDroppedAndDuplicatesCollapsed()
        {
            MessageResource message = Valid();
            message.Subjects = [" news ", "news", "   ", "sport"];

            Assert.Equal(["news", "sport"], MessageResourceMapper.ToEnvelope(message, Id).Subject);
        }

        [Fact]
        public void AVersionBelowOneIsRejected()
        {
            MessageResource message = Valid();
            message.Version = 0;

            Assert.Throws<InvalidDataException>(() => MessageResourceMapper.ToEnvelope(message, Id));
        }

        [Fact]
        public void ContentOverTheWireLimitIsRejected()
        {
            MessageResource message = Valid();
            message.Content = new string('x', MessageResourceMapper.MaxContentBytes);

            Assert.Throws<InvalidDataException>(() => MessageResourceMapper.ToEnvelope(message, Id));
        }

        [Fact]
        public void EmptyContentIsAcceptedBecauseItIsAValidMessage()
        {
            MessageResource message = Valid();
            message.Content = string.Empty;

            Assert.Equal(string.Empty, MessageResourceMapper.ToResource(
                MessageResourceMapper.ToEnvelope(message, Id)).Content);
        }
    }

    public class ResourceSerializerTests
    {
        private static MessageResource Message() => new()
        {
            MessageId = Guid.Parse("0194f0c0-0000-7000-8000-000000000001").ToString(),
            SenderId = Guid.Parse("0194f0c0-0000-7000-8000-000000000002").ToString(),
            TimeStamp = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc),
            Version = 2,
            Subjects = ["news", "sport"],
            Content = "hello",
        };

        [Theory]
        [InlineData(WarehouseFormat.Json)]
        [InlineData(WarehouseFormat.Xml)]
        public void AMessageRoundTripsInBothRepresentations(WarehouseFormat format)
        {
            MessageResource original = Message();

            byte[] payload = ResourceSerializer.Serialize(original, format);
            MessageResource restored = ResourceSerializer.Deserialize<MessageResource>(payload, format);

            Assert.Equal(original.MessageId, restored.MessageId);
            Assert.Equal(original.Subjects, restored.Subjects);
            Assert.Equal(original.Content, restored.Content);
            Assert.Equal(original.Version, restored.Version);
        }

        [Theory]
        [InlineData(WarehouseFormat.Json)]
        [InlineData(WarehouseFormat.Xml)]
        public void APageOfMessagesRoundTripsInBothRepresentations(WarehouseFormat format)
        {
            var page = new MessagePageResource { Offset = 1, Limit = 5, Total = 9, Items = [Message()] };

            MessagePageResource restored = ResourceSerializer.Deserialize<MessagePageResource>(
                ResourceSerializer.Serialize(page, format), format);

            Assert.Equal(9, restored.Total);
            Assert.Single(restored.Items);
            Assert.Equal("hello", restored.Items[0].Content);
        }

        [Fact]
        public void TheMediaTypeFollowsTheChosenFormat()
        {
            Assert.Equal("application/json", ResourceSerializer.MediaType(WarehouseFormat.Json));
            Assert.Equal("application/xml", ResourceSerializer.MediaType(WarehouseFormat.Xml));
        }

        [Theory]
        [InlineData(WarehouseFormat.Json)]
        [InlineData(WarehouseFormat.Xml)]
        public void AMalformedPayloadIsReportedAsInvalidData(WarehouseFormat format)
        {
            byte[] garbage = System.Text.Encoding.UTF8.GetBytes("not a payload at all");

            Assert.Throws<InvalidDataException>(
                () => ResourceSerializer.Deserialize<MessageResource>(garbage, format));
        }
    }

    public class PageRequestTests
    {
        [Fact]
        public void OmittedValuesFallBackToTheFirstPage()
        {
            PageRequest page = PageRequest.Create(null, null);

            Assert.Equal(0, page.Offset);
            Assert.Equal(PageRequest.DefaultLimit, page.Limit);
        }

        [Fact]
        public void ExplicitValuesAreKept()
        {
            PageRequest page = PageRequest.Create(4, 7);

            Assert.Equal(4, page.Offset);
            Assert.Equal(7, page.Limit);
        }

        // Clamping silently would hide a client bug.
        [Theory]
        [InlineData(-1, 10)]
        [InlineData(0, 0)]
        [InlineData(0, PageRequest.MaxLimit + 1)]
        public void OutOfRangeValuesAreRejected(int offset, int limit)
        {
            Assert.Throws<InvalidDataException>(() => PageRequest.Create(offset, limit));
        }

        [Fact]
        public void TheMaximumLimitItselfIsAccepted()
        {
            Assert.Equal(PageRequest.MaxLimit, PageRequest.Create(0, PageRequest.MaxLimit).Limit);
        }
    }

    public class EnvironmentReaderTests
    {
        private static EnvironmentReader Reader(params (string Key, string Value)[] values) =>
            new(values.ToDictionary(pair => pair.Key, pair => (string?)pair.Value, StringComparer.OrdinalIgnoreCase));

        [Fact]
        public void AMissingValueFallsBackToTheDefault()
        {
            Assert.Equal("fallback", Reader().Text("MISSING", "fallback"));
            Assert.Equal(7, Reader().Integer("MISSING", 7));
        }

        [Fact]
        public void ABlankValueIsTreatedAsMissing()
        {
            Assert.Equal("fallback", Reader(("KEY", "   ")).Text("KEY", "fallback"));
        }

        [Fact]
        public void ValuesAreTrimmedAndTyped()
        {
            EnvironmentReader reader = Reader(("TEXT", " value "), ("NUMBER", " 42 "), ("REAL", "0.25"));

            Assert.Equal("value", reader.Text("TEXT", string.Empty));
            Assert.Equal(42, reader.Integer("NUMBER", 0));
            Assert.Equal(0.25, reader.Number("REAL", 0));
        }

        [Fact]
        public void MillisecondsAreReadAsATimeSpan()
        {
            Assert.Equal(TimeSpan.FromMilliseconds(250), Reader(("WAIT", "250")).Milliseconds("WAIT", TimeSpan.Zero));
        }

        [Fact]
        public void AListIsSplitOnCommasWithBlanksDropped()
        {
            Assert.Equal(["a", "b"], Reader(("LIST", " a , , b ")).List("LIST"));
        }

        [Fact]
        public void AnUnsetListIsEmpty()
        {
            Assert.Empty(Reader().List("LIST"));
        }

        // A typo in a numeric variable must fail at startup, not silently use a default.
        [Fact]
        public void AValueThatIsNotANumberIsRejected()
        {
            Assert.Throws<InvalidDataException>(() => Reader(("NUMBER", "ten")).Integer("NUMBER", 0));
        }
    }

    public class ClientEndpointSettingsTests
    {
        [Fact]
        public void TheFormatDefaultsToJsonWhenNotGiven()
        {
            Assert.Equal(WarehouseFormat.Json, ClientEndpointSettings.ParseFormat(null));
            Assert.Equal(WarehouseFormat.Json, ClientEndpointSettings.ParseFormat("  "));
        }

        [Theory]
        [InlineData("xml", WarehouseFormat.Xml)]
        [InlineData("XML", WarehouseFormat.Xml)]
        [InlineData("Json", WarehouseFormat.Json)]
        public void TheFormatNameIsCaseInsensitive(string value, WarehouseFormat expected)
        {
            Assert.Equal(expected, ClientEndpointSettings.ParseFormat(value));
        }

        [Fact]
        public void AnUnknownFormatIsRejected()
        {
            Assert.Throws<InvalidDataException>(() => ClientEndpointSettings.ParseFormat("yaml"));
        }

        [Fact]
        public void AValidEndpointIsAccepted()
        {
            ClientEndpointSettings settings = ClientEndpointSettings.Create("http://localhost:7000", "xml", 1000);

            Assert.Equal(new Uri("http://localhost:7000"), settings.BaseAddress);
            Assert.Equal(WarehouseFormat.Xml, settings.Format);
            Assert.Equal(TimeSpan.FromSeconds(1), settings.RequestTimeout);
        }

        [Theory]
        [InlineData("")]
        [InlineData("localhost:7000")]
        [InlineData("ftp://localhost")]
        public void AnAddressThatIsNotHttpIsRejected(string address)
        {
            Assert.Throws<InvalidDataException>(() => ClientEndpointSettings.Create(address, "json", 1000));
        }

        [Fact]
        public void ATimeoutBelowOneMillisecondIsRejected()
        {
            Assert.Throws<InvalidDataException>(
                () => ClientEndpointSettings.Create("http://localhost:7000", "json", 0));
        }
    }
}
