namespace http_contracts.Contracts
{
    // One message leased to a receiver by GET /subscriptions/{name}/deliveries.
    // Attempt is the delivery attempt this lease represents, starting at 1.
    public class DeliveryResource
    {
        public MessageResource Message { get; set; } = new();
        public int Attempt { get; set; }
    }

    public class DeliveryBatchResource
    {
        public List<DeliveryResource> Items { get; set; } = new();
    }

    // Body of POST .../nack. Retryable = true delays the redelivery,
    // false moves the delivery to the dead letter state.
    public class NackResource
    {
        public string Reason { get; set; } = string.Empty;
        public bool Retryable { get; set; }
    }

    // Recorded is false when the delivery was already in a final state,
    // which is the normal answer to a replayed ack.
    public class AckResultResource
    {
        public bool Recorded { get; set; }
    }

    // Delivery state of one message, polled by the source node with
    // GET /messages/{id}/deliveries to see the changes its message produced.
    public class DeliveryStatusResource
    {
        public string ReceiverId { get; set; } = string.Empty;
        public string Status { get; set; } = string.Empty;
        public int Attempts { get; set; }
        public DateTime NextAttemptAt { get; set; }
        public string LastError { get; set; } = string.Empty;
    }

    public class DeliveryStatusListResource
    {
        public string MessageId { get; set; } = string.Empty;
        public List<DeliveryStatusResource> Items { get; set; } = new();
    }
}
