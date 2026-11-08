using db_service.Models;
using shared.Models;

namespace db_service.Interfaces
{
    // Read side of the store, used by the data-warehouse node to answer client GETs.
    // Kept apart from IMessageService2 (which owns publishing and delivery state)
    // so the two responsibilities can change independently.
    public interface IMessageQueryService
    {
        Task<MessageEnvelope?> GetMessageAsync(Guid messageId);

        // Empty subjects means "every subject".
        Task<MessagePage> GetMessagePageAsync(IReadOnlyCollection<string> subjects, int offset, int limit);

        Task<IReadOnlyList<DeliveryStatusRow>> GetDeliveryStatusesAsync(Guid messageId);
    }
}
