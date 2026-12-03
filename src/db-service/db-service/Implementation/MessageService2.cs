using db_service.Interfaces;
using db_service.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Internal;
using Microsoft.VisualBasic;
using shared.Enums;
using shared.Models;
using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Linq;
using System.Runtime.InteropServices.Marshalling;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace db_service.Implementation
{
    public class MessageService2 : IMessageService2
    {
        private readonly IDbContextFactory<BrokerDbContext> _contextFactory;

        public MessageService2(IDbContextFactory<BrokerDbContext> contextFactory)
        {
            _contextFactory = contextFactory;
        }
        private async Task AddMessageAsync(BrokerDbContext db, MessageEnvelope message)
        {

            List<string> subjectNames = message.Subject.Distinct().ToList();

            List<SubjectDbModel> existingSubjects = await db.Subjects
                .Where(s => subjectNames.Contains(s.Name))
                .ToListAsync();
            List<string> existingNames = existingSubjects.Select(s => s.Name).ToList();

            List<SubjectDbModel> newSubjects = subjectNames
                .Except(existingNames)
                .Select(name => new SubjectDbModel { Name = name })
                .ToList();

            var storedMessage = new MessageDbModel
            {
                Id = message.MessageId,
                SenderId = message.SenderId,
                TimeStamp = message.TimeStamp,
                Version = message.Version,
                JsonPayload = message.JsonPayload.GetRawText(),
                Subjects = existingSubjects.Concat(newSubjects).ToList(),
            };

            db.Messages.Add(storedMessage);
        }
        private void AddDelivery(BrokerDbContext db, Guid messageID, IReadOnlyCollection<Guid> receiverIds)
        {
            var timeNow = DateTime.UtcNow;
            foreach (var receiver in receiverIds.Distinct())
            {
                var delivery = new DeliveryDbModel
                {
                    MessageId = messageID,
                    ReceiverId = receiver,
                    Status = DeliveryStatus.Pending,
                    Attempts = 0,
                    NextAttemptAt = timeNow,
                };
                db.Deliveries.Add(delivery);
            }
        }
        public async Task<bool> StoreMessageIfNewAsync(MessageEnvelope message, IReadOnlyCollection<Guid> receiverIds)
        {
            const int maxAttempts = 3;
            DbUpdateException? lastError = null;
            for (int attempt = 0; attempt < maxAttempts; attempt++)
            {
                await using var db = await _contextFactory.CreateDbContextAsync();
                await AddMessageAsync(db, message);
                AddDelivery(db, message.MessageId, receiverIds);
                try
                {
                    await db.SaveChangesAsync();
                    return true;
                }
                catch (DbUpdateException ex)
                {
                    // MessageId este cheie primara, conflictul inseamna ca senderul a retrimis mesajul
                    if (await MessageExistsAsync(message.MessageId))
                    {
                        return false;
                    }
                    // Eroare tranzitorie, se reincearca pe un context nou
                    lastError = ex;
                }
            }
            // fix silent failure throw exception
            throw new InvalidOperationException(
                    $"Could not store message {message.MessageId} after {maxAttempts} attempts", lastError);
        }
        /// <summary>
        /// IDEMPOTENT
        /// ATOMIC
        /// Does not work when acked
        /// </summary>
        /// <param name="messageId"></param>
        /// <param name="receiverID"></param>
        /// <returns></returns>
        public async Task<int> MarkAckedAsync(Guid messageId, Guid receiverID)
        {
            await using var db = await _contextFactory.CreateDbContextAsync();
            return await db.Deliveries.Where(d => d.MessageId == messageId && d.ReceiverId == receiverID && (d.Status == DeliveryStatus.Pending || d.Status == DeliveryStatus.DeadLettered))
                .ExecuteUpdateAsync(d => d.SetProperty(delivery => delivery.Status, DeliveryStatus.Acked)
                .SetProperty(d => d.LastError, string.Empty));
        }
        /// <summary>
        /// IDEMPOTENT
        /// ATOMIC
        /// ONLY WORKS WHEN STATUS IS PENDING
        /// </summary>
        /// <param name="messageId"></param>
        /// <param name="receiverId"></param>
        /// <param name="reason"></param>
        /// <param name="nextAttemptAt"></param>
        /// <returns></returns>
        public async Task<int> MarkRetryLaterAsync(Guid messageId, Guid receiverId, string reason, DateTime nextAttemptAt)
        {
            await using var db = await _contextFactory.CreateDbContextAsync();
            return await db.Deliveries.Where(d => d.MessageId == messageId && d.ReceiverId == receiverId && d.Status == DeliveryStatus.Pending)
                .ExecuteUpdateAsync(d => d.SetProperty(delivery => delivery.LastError, reason)
                .SetProperty(delivery => delivery.NextAttemptAt, nextAttemptAt)
                // The lease ended with the nack: a replayed pull must not get it back early
                .SetProperty(delivery => delivery.LeaseId, (Guid?)null));
        }
        /// <summary>
        /// IDEMPOTENT
        /// ATOMIC
        /// ONLY WORKS WHEN STATUS IS PENDING
        /// </summary>
        /// <param name="messageId"></param>
        /// <param name="receiverId"></param>
        /// <param name="reason"></param>
        /// <returns></returns>
        public async Task<int> MarkDeadLetterAsync(Guid messageId, Guid receiverId, string reason)
        {
            await using var db = await _contextFactory.CreateDbContextAsync();
            return await db.Deliveries.Where(d => d.MessageId == messageId && d.ReceiverId == receiverId && d.Status == DeliveryStatus.Pending)
                .ExecuteUpdateAsync(d => d.SetProperty(delivery => delivery.Status, DeliveryStatus.DeadLettered)
                .SetProperty(delivery => delivery.LastError, reason));
        }
        /// <summary>
        /// ATOMIC
        /// ONLY WORKS WHEN STATUS IS PENDING
        /// </summary>
        /// <param name="messageId"></param>
        /// <param name="receiverId"></param>
        /// <param name="nextAttemptAt"></param>
        /// <returns></returns>
        public async Task<int> RecordAttemptAsync(Guid messageId, Guid receiverId,DateTime now,DateTime nextAttemptAt)
        {
            await using var db = await _contextFactory.CreateDbContextAsync();
            return await db.Deliveries.Where(d => d.MessageId == messageId && d.ReceiverId == receiverId && d.Status == DeliveryStatus.Pending
                                             // The dateTime comparison below is to guard against a race condition
                                             // where nextAttempt is called by 2 threads at the same time
                                             && d.NextAttemptAt <= now)
                .ExecuteUpdateAsync(d => d.SetProperty(delivery => delivery.NextAttemptAt, nextAttemptAt)
                .SetProperty(delivery => delivery.Attempts, delivery => delivery.Attempts + 1));
        }
        /// <summary>
        /// ATOMIC
        /// ONLY WORKS WHEN STATUS IS PENDING AND THE DELIVERY IS DUE
        /// RecordAttemptAsync plus the id of the pull request that took the lease
        /// </summary>
        public async Task<int> ClaimLeaseAsync(Guid messageId, Guid receiverId, DateTime now, DateTime leaseUntil, Guid leaseId)
        {
            await using var db = await _contextFactory.CreateDbContextAsync();
            return await db.Deliveries.Where(d => d.MessageId == messageId && d.ReceiverId == receiverId && d.Status == DeliveryStatus.Pending
                                             && d.NextAttemptAt <= now)
                .ExecuteUpdateAsync(d => d.SetProperty(delivery => delivery.NextAttemptAt, leaseUntil)
                .SetProperty(delivery => delivery.Attempts, delivery => delivery.Attempts + 1)
                .SetProperty(delivery => delivery.LeaseId, (Guid?)leaseId));
        }

        /// <summary>
        /// READ ONLY
        /// The deliveries a previous pull with the same id leased and whose lease is still running
        /// </summary>
        public async Task<List<DueDelivery>> GetLeasedDeliveriesAsync(Guid receiverId, Guid leaseId, DateTime now, int batchSize)
        {
            Guid? lease = leaseId;
            await using var db = await _contextFactory.CreateDbContextAsync();
            return await db.Deliveries
                .Where(d => d.Status == DeliveryStatus.Pending && d.ReceiverId == receiverId
                            && d.LeaseId == lease && d.NextAttemptAt > now)
                .OrderBy(d => d.NextAttemptAt)
                .Take(batchSize)
                .Select(d => new DueDelivery(d.MessageId, d.ReceiverId, d.Attempts))
                .ToListAsync();
        }

        public async Task<bool> MessageExistsAsync(Guid messageId)
        {
            await using var db = await _contextFactory.CreateDbContextAsync();
            return await db.Messages.AnyAsync(m => m.Id == messageId);
        }
        public async Task<List<DueDelivery>> GetDueDeliveriesAsync(DateTime now, IReadOnlyCollection<Guid> connectedReceiverIds, int batchSize)
        {
            await using var db = await _contextFactory.CreateDbContextAsync();
            return await db.Deliveries
                .Where(d => d.Status == DeliveryStatus.Pending && d.NextAttemptAt <= now && connectedReceiverIds.Contains(d.ReceiverId))
                .OrderBy(d => d.NextAttemptAt)
                .Take(batchSize)
                .Select(d => new DueDelivery(d.MessageId, d.ReceiverId, d.Attempts))
                .ToListAsync();
        }
        public async Task<MessageEnvelope?> LoadEnvelopeAsync(Guid messageId)
        {
            await using var db = await _contextFactory.CreateDbContextAsync();
            MessageRow? row = await MessageEnvelopeProjection
                .Project(db.Messages.Where(m => m.Id == messageId))
                .FirstOrDefaultAsync();
            return row is null ? null : MessageEnvelopeProjection.ToEnvelope(row);
        }
        public async Task EnsureCreatedAsync()
        {
            await using var db = await _contextFactory.CreateDbContextAsync();
            await db.Database.EnsureCreatedAsync();
            await AddLeaseColumnIfMissingAsync(db);
        }

        // EnsureCreated does not touch a database that already exists, so a store created
        // before Deliveries.LeaseId existed (a docker volume from an older build) gets the
        // column here. A fresh database already has it and SQLite reports a duplicate.
        private const string AddLeaseColumnSql = "ALTER TABLE \"Deliveries\" ADD COLUMN \"LeaseId\" TEXT NULL";

        // PostgreSQL (part 4) knows IF NOT EXISTS, and a Guid is a uuid there, not TEXT.
        private const string AddLeaseColumnPostgresSql =
            "ALTER TABLE \"Deliveries\" ADD COLUMN IF NOT EXISTS \"LeaseId\" uuid NULL";

        private static async Task AddLeaseColumnIfMissingAsync(BrokerDbContext db)
        {
            bool postgres = db.Database.ProviderName?.Contains("Npgsql", StringComparison.OrdinalIgnoreCase) == true;
            try
            {
                await db.Database.ExecuteSqlRawAsync(postgres ? AddLeaseColumnPostgresSql : AddLeaseColumnSql);
            }
            catch (DbException ex) when (ex.Message.Contains("duplicate column", StringComparison.OrdinalIgnoreCase))
            {
            }
        }

        // LAB 2 METHODS
        public async Task UpsertSubscriptionAsync(Guid receiverId, string name, IReadOnlyCollection<string> subjects)
        {
            List<string> wanted = subjects
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Select(s => s.Trim())
                .Distinct()
                .ToList();

            const int maxAttempts = 3;
            for (int attempt = 0; attempt < maxAttempts; attempt++)
            {
                await using var db = await _contextFactory.CreateDbContextAsync();

                SubscriptionDbModel? subscription = await db.Subscriptions
                    .Include(s => s.Subjects)
                    .FirstOrDefaultAsync(s => s.ReceiverId == receiverId);

                if (subscription is null)
                {
                    subscription = new SubscriptionDbModel { ReceiverId = receiverId };
                    db.Subscriptions.Add(subscription);
                }

                subscription.Name = name;
                subscription.UpdatedAt = DateTime.UtcNow;

                List<SubscriptionSubjectDbModel> removed = subscription.Subjects
                    .Where(s => !wanted.Contains(s.Subject))
                    .ToList();
                db.SubscriptionSubjects.RemoveRange(removed);
                foreach (var row in removed)
                {
                    subscription.Subjects.Remove(row);
                }

                List<string> existing = subscription.Subjects.Select(s => s.Subject).ToList();
                foreach (string subject in wanted.Except(existing))
                {
                    subscription.Subjects.Add(new SubscriptionSubjectDbModel
                    {
                        ReceiverId = receiverId,
                        Subject = subject
                    });
                }

                try
                {
                    await db.SaveChangesAsync();
                    return;
                }
                catch (DbUpdateException)
                {
                    // probable race condition, retry
                    if (attempt == maxAttempts - 1)
                    {
                        throw;
                    }
                }
            }
        }
        public async Task<IReadOnlyCollection<Guid>> GetSubscriberIdsForSubjectsAsync(IEnumerable<string> subjects)
        {
            List<string> names = subjects
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Select(s => s.Trim())
                .Distinct()
                .ToList();
            if (names.Count == 0)
            {
                return Array.Empty<Guid>();
            }

            await using var db = await _contextFactory.CreateDbContextAsync();
            return await db.SubscriptionSubjects
                .Where(s => names.Contains(s.Subject))
                .Select(s => s.ReceiverId)
                .Distinct()
                .ToListAsync();
        }

        /// <summary>
        /// IDEMPOTENT
        /// ATOMIC
        /// ONLY WORKS WHEN STATUS IS PENDING
        /// Amana doar relivrarea, NU incrementeaza Attempts: un consumator lent
        /// nu trebuie sa consume incercari si sa ajunga in DLQ
        /// </summary>
        public async Task<int> ExtendLeaseAsync(Guid messageId, Guid receiverId, DateTime nextAttemptAt)
        {
            await using var db = await _contextFactory.CreateDbContextAsync();
            return await db.Deliveries
                .Where(d => d.MessageId == messageId && d.ReceiverId == receiverId && d.Status == DeliveryStatus.Pending)
                .ExecuteUpdateAsync(d => d.SetProperty(delivery => delivery.NextAttemptAt, nextAttemptAt));
        }

    }
}
