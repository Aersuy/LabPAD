using db_service.Interfaces;
using db_service.Models;
using Microsoft.EntityFrameworkCore;
using shared.Models;

namespace db_service.Implementation
{
    // Read side of the store. Every call opens its own context from the pool,
    // so concurrent requests of the warehouse node never share a DbContext.
    public class MessageQueryService : IMessageQueryService
    {
        private readonly IDbContextFactory<BrokerDbContext> _contextFactory;

        public MessageQueryService(IDbContextFactory<BrokerDbContext> contextFactory)
        {
            _contextFactory = contextFactory;
        }

        public async Task<MessageEnvelope?> GetMessageAsync(Guid messageId)
        {
            await using var db = await _contextFactory.CreateDbContextAsync();
            MessageRow? row = await MessageEnvelopeProjection
                .Project(db.Messages.Where(m => m.Id == messageId))
                .FirstOrDefaultAsync();
            return row is null ? null : MessageEnvelopeProjection.ToEnvelope(row);
        }

        public async Task<MessagePage> GetMessagePageAsync(IReadOnlyCollection<string> subjects, int offset, int limit)
        {
            await using var db = await _contextFactory.CreateDbContextAsync();
            IQueryable<MessageDbModel> matching = FilterBySubjects(db.Messages, subjects);

            int total = await matching.CountAsync();
            List<MessageRow> rows = await MessageEnvelopeProjection
                .Project(OrderForPaging(matching).Skip(offset).Take(limit))
                .ToListAsync();

            return new MessagePage(offset, limit, total, rows.Select(MessageEnvelopeProjection.ToEnvelope).ToList());
        }

        public async Task<IReadOnlyList<DeliveryStatusRow>> GetDeliveryStatusesAsync(Guid messageId)
        {
            await using var db = await _contextFactory.CreateDbContextAsync();
            return await db.Deliveries
                .Where(d => d.MessageId == messageId)
                .OrderBy(d => d.ReceiverId)
                .Select(d => new DeliveryStatusRow(d.ReceiverId, d.Status, d.Attempts, d.NextAttemptAt, d.LastError))
                .ToListAsync();
        }

        private static IQueryable<MessageDbModel> FilterBySubjects(
            IQueryable<MessageDbModel> messages, IReadOnlyCollection<string> subjects)
        {
            if (subjects.Count == 0)
            {
                return messages;
            }
            return messages.Where(m => m.Subjects.Any(s => subjects.Contains(s.Name)));
        }

        // Newest first, with the id as tie breaker: without a total order the same
        // message could appear on two pages or on none.
        private static IQueryable<MessageDbModel> OrderForPaging(IQueryable<MessageDbModel> messages) =>
            messages.OrderByDescending(m => m.TimeStamp).ThenBy(m => m.Id);
    }
}
