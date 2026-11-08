using shared.Models;

namespace db_service.Models
{
    // One page of stored messages plus the total number of matches, so a client
    // paging with offset/limit knows when it has read everything.
    public record MessagePage(int Offset, int Limit, int Total, IReadOnlyList<MessageEnvelope> Items);
}
