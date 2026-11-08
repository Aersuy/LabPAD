using http_contracts.Contracts;
using shared.Enums;
using shared.Models;
using System.Text;
using System.Text.Json;

namespace http_contracts.Mapping
{
    // Converts between the HTTP resource (wire format of part 3) and
    // shared.Models.MessageEnvelope, used by the db-service and the data handlers.
    // Every resource coming from the network goes through ToEnvelope, which
    // validates it and throws InvalidDataException when it is not valid.
    public static class MessageResourceMapper
    {
        // Same limit as MessageProtocol.MaxBytes from part 1.
        public const int MaxContentBytes = 1000000;

        public static MessageEnvelope ToEnvelope(MessageResource? resource, Guid routeMessageId)
        {
            if (resource is null)
            {
                throw new InvalidDataException("Message body is missing");
            }
            RequireMatchingId(resource.MessageId, routeMessageId);
            return new MessageEnvelope
            {
                MessageType = MessageType.Data,
                MessageId = routeMessageId,
                SenderId = ParseId(resource.SenderId, nameof(resource.SenderId)),
                TimeStamp = RequireTimeStamp(resource.TimeStamp),
                Subject = RequireSubjects(resource.Subjects),
                Version = RequireVersion(resource.Version),
                JsonPayload = JsonSerializer.SerializeToElement(new DataPayload { Content = RequireContent(resource.Content) }),
            };
        }

        public static MessageResource ToResource(MessageEnvelope envelope)
        {
            ArgumentNullException.ThrowIfNull(envelope);
            return new MessageResource
            {
                MessageId = envelope.MessageId.ToString(),
                SenderId = envelope.SenderId.ToString(),
                TimeStamp = DateTime.SpecifyKind(envelope.TimeStamp, DateTimeKind.Utc),
                Version = envelope.Version,
                Subjects = envelope.Subject.ToList(),
                Content = ReadContent(envelope.JsonPayload),
            };
        }

        public static Guid ParseId(string? value, string name)
        {
            if (!Guid.TryParse(value, out Guid id) || id == Guid.Empty)
            {
                throw new InvalidDataException($"{name} is not a valid id");
            }
            return id;
        }

        // The id in the URI is the identity of the resource. A body that disagrees
        // with it is a client bug, not something to silently prefer one side of.
        private static void RequireMatchingId(string? bodyMessageId, Guid routeMessageId)
        {
            if (string.IsNullOrWhiteSpace(bodyMessageId))
            {
                return;
            }
            if (ParseId(bodyMessageId, "MessageId") != routeMessageId)
            {
                throw new InvalidDataException("MessageId in the body does not match the one in the URI");
            }
        }

        private static DateTime RequireTimeStamp(DateTime timeStamp)
        {
            if (timeStamp == default)
            {
                throw new InvalidDataException("TimeStamp is missing");
            }
            return timeStamp.ToUniversalTime();
        }

        private static List<string> RequireSubjects(List<string>? subjects)
        {
            List<string> cleaned = (subjects ?? new List<string>())
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Select(s => s.Trim())
                .Distinct()
                .ToList();
            if (cleaned.Count == 0)
            {
                throw new InvalidDataException("At least one subject is required");
            }
            return cleaned;
        }

        private static int RequireVersion(int version)
        {
            if (version < 1)
            {
                throw new InvalidDataException($"Invalid version {version}");
            }
            return version;
        }

        private static string RequireContent(string? content)
        {
            string value = content ?? string.Empty;
            if (Encoding.UTF8.GetByteCount(value) >= MaxContentBytes)
            {
                throw new InvalidDataException("Content too large");
            }
            return value;
        }

        private static string ReadContent(JsonElement payload)
        {
            DataPayload? data;
            try { data = payload.Deserialize<DataPayload>(); }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException)
            {
                throw new InvalidDataException("Stored payload is malformed", ex);
            }
            if (data?.Content is null)
            {
                throw new InvalidDataException("Stored payload has no content");
            }
            return data.Content;
        }
    }
}
