using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace db_service.Models
{
    public enum DeliveryStatus { Pending, Acked, DeadLettered }

    public class DeliveryDbModel
    {
        public Guid MessageId { get; set; }
        public Guid ReceiverId { get; set; }
        public DeliveryStatus Status { get; set; }
        public int Attempts { get; set; }
        public DateTime NextAttemptAt { get; set; }
        public string? LastError { get; set; }
        // Identifies the pull request that leased this delivery (HTTP part only). A pull
        // repeated with the same id gets the same deliveries back instead of new ones,
        // which makes the pull safe to retry. Null when leased without one (gRPC part).
        public Guid? LeaseId { get; set; }
        public MessageDbModel Message { get; set; } = null!;
    }
}
