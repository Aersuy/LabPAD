using db_service.Models;
using shared.Enums;
using shared.Models;
using System.Text.Json;

namespace db_service.Implementation
{
    // The stored shape of a message, flat enough for EF Core to project into.
    internal record MessageRow(
        Guid Id,
        Guid SenderId,
        DateTime TimeStamp,
        int Version,
        string JsonPayload,
        List<string> Subjects);

    // Shared read projection, so every query that returns messages produces
    // the same MessageEnvelope.
    internal static class MessageEnvelopeProjection
    {
        internal static IQueryable<MessageRow> Project(IQueryable<MessageDbModel> messages) =>
            messages.Select(m => new MessageRow(
                m.Id,
                m.SenderId,
                m.TimeStamp,
                m.Version,
                m.JsonPayload,
                m.Subjects.Select(s => s.Name).ToList()));

        internal static MessageEnvelope ToEnvelope(MessageRow row) => new()
        {
            MessageType = MessageType.Data,
            MessageId = row.Id,
            SenderId = row.SenderId,
            TimeStamp = row.TimeStamp,
            Version = row.Version,
            Subject = row.Subjects,
            JsonPayload = JsonSerializer.Deserialize<JsonElement>(row.JsonPayload),
        };
    }
}
