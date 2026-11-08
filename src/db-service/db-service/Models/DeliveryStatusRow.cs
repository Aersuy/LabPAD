namespace db_service.Models
{
    // Delivery state of one message towards one receiver, as read by the source node.
    public record DeliveryStatusRow(
        Guid ReceiverId,
        DeliveryStatus Status,
        int Attempts,
        DateTime NextAttemptAt,
        string? LastError);
}
