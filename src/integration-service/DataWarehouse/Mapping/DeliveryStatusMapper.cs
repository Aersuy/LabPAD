using db_service.Models;
using http_contracts.Contracts;

namespace DataWarehouse.Mapping
{
    // Delivery rows as the source node reads them when it polls for the changes
    // its message produced.
    public static class DeliveryStatusMapper
    {
        public static DeliveryStatusListResource ToResource(Guid messageId, IReadOnlyList<DeliveryStatusRow> rows)
        {
            ArgumentNullException.ThrowIfNull(rows);
            return new DeliveryStatusListResource
            {
                MessageId = messageId.ToString(),
                Items = rows.Select(ToResource).ToList(),
            };
        }

        private static DeliveryStatusResource ToResource(DeliveryStatusRow row) => new()
        {
            ReceiverId = row.ReceiverId.ToString(),
            Status = row.Status.ToString(),
            Attempts = row.Attempts,
            NextAttemptAt = DateTime.SpecifyKind(row.NextAttemptAt, DateTimeKind.Utc),
            LastError = row.LastError ?? string.Empty,
        };
    }
}
