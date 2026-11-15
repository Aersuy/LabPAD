using http_contracts.Client;
using http_contracts.Contracts;
using shared.Identity;
using System.Net;
using System.Net.Http.Json;

namespace UnitTests.Http
{
    // Regression cover for the functionality carried over from parts 1 and 2:
    // durable subscriptions, at least once delivery, idempotent ack, nack with and
    // without retry, dead lettering after too many attempts, and the lease that lets
    // a slow consumer keep a message.
    public class WarehouseDeliveryTests
    {
        private const string Subject = "news";

        private static MessageResource NewMessage(string content, string subject = Subject) => new()
        {
            MessageId = Guid.CreateVersion7().ToString(),
            SenderId = Guid.CreateVersion7().ToString(),
            TimeStamp = DateTime.UtcNow,
            Version = 1,
            Subjects = [subject],
            Content = content,
        };

        [Fact]
        public async Task SubscribingReturnsTheIdDerivedFromTheName()
        {
            await using WarehouseServerFixture warehouse = await WarehouseServerFixture.StartAsync();

            SubscriptionResource stored = await warehouse.TypedClient()
                .PutSubscriptionAsync("Alice", [Subject], default);

            Assert.Equal("alice", stored.ReceiverName);
            Assert.Equal(ReceiverIdentity.FromName("alice").ToString(), stored.ReceiverId);
        }

        [Fact]
        public async Task ResubscribingReplacesTheSubjectsOfTheSameReceiver()
        {
            await using WarehouseServerFixture warehouse = await WarehouseServerFixture.StartAsync();
            WarehouseClient client = warehouse.TypedClient();
            await client.PutSubscriptionAsync("alice", [Subject], default);

            SubscriptionResource updated = await client.PutSubscriptionAsync("alice", ["sport"], default);

            Assert.Equal(["sport"], updated.Subjects);
        }

        [Fact]
        public async Task ASubscriptionWithoutSubjectsIsRejected()
        {
            await using WarehouseServerFixture warehouse = await WarehouseServerFixture.StartAsync();

            HttpResponseMessage reply = await warehouse.Client.PutAsJsonAsync(
                "/subscriptions/alice", new SubscriptionResource { ReceiverName = "alice", Subjects = [] });

            Assert.Equal(HttpStatusCode.BadRequest, reply.StatusCode);
        }

        [Fact]
        public async Task AnEmptyReceiverNameIsRejected()
        {
            await using WarehouseServerFixture warehouse = await WarehouseServerFixture.StartAsync();

            HttpResponseMessage reply = await warehouse.Client.GetAsync("/subscriptions/%20/deliveries");

            Assert.Equal(HttpStatusCode.BadRequest, reply.StatusCode);
        }

        [Fact]
        public async Task AMessageIsCountedAgainstTheSubscribersOfItsSubject()
        {
            await using WarehouseServerFixture warehouse = await WarehouseServerFixture.StartAsync();
            WarehouseClient client = warehouse.TypedClient();
            await client.PutSubscriptionAsync("alice", [Subject], default);

            StoreResultResource stored = await client.PutMessageAsync(NewMessage("hello"), default);

            Assert.Equal(1, stored.TargetReceivers);
        }

        [Fact]
        public async Task AMessageWithNoSubscriberIsAcceptedButHasNoTarget()
        {
            await using WarehouseServerFixture warehouse = await WarehouseServerFixture.StartAsync();

            StoreResultResource stored = await warehouse.TypedClient().PutMessageAsync(NewMessage("hello"), default);

            Assert.Equal(0, stored.TargetReceivers);
            Assert.False(stored.Duplicate);
        }

        [Fact]
        public async Task ASubscriberPullsTheMessagesOfItsSubject()
        {
            await using WarehouseServerFixture warehouse = await WarehouseServerFixture.StartAsync();
            WarehouseClient client = warehouse.TypedClient();
            await client.PutSubscriptionAsync("alice", [Subject], default);
            await client.PutMessageAsync(NewMessage("hello"), default);

            DeliveryBatchResource batch = await client.PullDeliveriesAsync("alice", 10, default);

            DeliveryResource delivery = Assert.Single(batch.Items);
            Assert.Equal("hello", delivery.Message.Content);
            Assert.Equal(1, delivery.Attempt);
        }

        [Fact]
        public async Task ASubscriberDoesNotSeeTheMessagesOfOtherSubjects()
        {
            await using WarehouseServerFixture warehouse = await WarehouseServerFixture.StartAsync();
            WarehouseClient client = warehouse.TypedClient();
            await client.PutSubscriptionAsync("alice", [Subject], default);
            await client.PutMessageAsync(NewMessage("not for alice", "sport"), default);

            Assert.Empty((await client.PullDeliveriesAsync("alice", 10, default)).Items);
        }

        // The subscription is durable: it was stored before the message existed.
        [Fact]
        public async Task AMessagePublishedWhileTheReceiverWasAwayIsStillWaitingForIt()
        {
            await using WarehouseServerFixture warehouse = await WarehouseServerFixture.StartAsync();
            WarehouseClient client = warehouse.TypedClient();
            await client.PutSubscriptionAsync("bob", [Subject], default);

            await client.PutMessageAsync(NewMessage("while offline"), default);
            DeliveryBatchResource batch = await client.PullDeliveriesAsync("bob", 10, default);

            Assert.Equal("while offline", Assert.Single(batch.Items).Message.Content);
        }

        // The lease is what stops the same message from being handed out twice while
        // the first receiver is still working on it.
        [Fact]
        public async Task ALeasedMessageIsNotHandedOutAgainImmediately()
        {
            await using WarehouseServerFixture warehouse = await WarehouseServerFixture.StartAsync();
            WarehouseClient client = warehouse.TypedClient();
            await client.PutSubscriptionAsync("alice", [Subject], default);
            await client.PutMessageAsync(NewMessage("hello"), default);

            await client.PullDeliveriesAsync("alice", 10, default);
            DeliveryBatchResource second = await client.PullDeliveriesAsync("alice", 10, default);

            Assert.Empty(second.Items);
        }

        // The reply of a pull can be lost (proxy timeout, retry on another node). The
        // same pullId gets the same deliveries back and spends no further attempt, so a
        // lost reply neither strands the deliveries until the lease expires nor pushes
        // them towards the dead letter state.
        [Fact]
        public async Task APullRepeatedWithTheSamePullIdGetsTheSameDeliveriesWithoutSpendingAnAttempt()
        {
            await using WarehouseServerFixture warehouse = await WarehouseServerFixture.StartAsync();
            WarehouseClient client = warehouse.TypedClient();
            await client.PutSubscriptionAsync("alice", [Subject], default);
            MessageResource message = NewMessage("hello");
            await client.PutMessageAsync(message, default);
            Guid pullId = Guid.CreateVersion7();

            DeliveryBatchResource first = await client.PullDeliveriesAsync("alice", 10, pullId, default);
            DeliveryBatchResource repeated = await client.PullDeliveriesAsync("alice", 10, pullId, default);

            Assert.Equal(message.MessageId, Assert.Single(first.Items).Message.MessageId);
            DeliveryResource again = Assert.Single(repeated.Items);
            Assert.Equal(message.MessageId, again.Message.MessageId);
            Assert.Equal(1, again.Attempt);
            DeliveryStatusListResource statuses = await client.GetDeliveryStatusesAsync(
                Guid.Parse(message.MessageId), default);
            Assert.Equal(1, Assert.Single(statuses.Items).Attempts);
        }

        [Fact]
        public async Task ADifferentPullIdDoesNotGetTheDeliveriesLeasedToAnotherPull()
        {
            await using WarehouseServerFixture warehouse = await WarehouseServerFixture.StartAsync();
            WarehouseClient client = warehouse.TypedClient();
            await client.PutSubscriptionAsync("alice", [Subject], default);
            await client.PutMessageAsync(NewMessage("hello"), default);

            await client.PullDeliveriesAsync("alice", 10, Guid.CreateVersion7(), default);
            DeliveryBatchResource other = await client.PullDeliveriesAsync("alice", 10, Guid.CreateVersion7(), default);

            Assert.Empty(other.Items);
        }

        // A repeated pull returns what it already holds and fills the remaining room with
        // new leases, so a message published in between is not left out.
        [Fact]
        public async Task ARepeatedPullAlsoLeasesWhatBecameDueSince()
        {
            await using WarehouseServerFixture warehouse = await WarehouseServerFixture.StartAsync();
            WarehouseClient client = warehouse.TypedClient();
            await client.PutSubscriptionAsync("alice", [Subject], default);
            await client.PutMessageAsync(NewMessage("first"), default);
            Guid pullId = Guid.CreateVersion7();
            await client.PullDeliveriesAsync("alice", 10, pullId, default);
            await client.PutMessageAsync(NewMessage("second"), default);

            DeliveryBatchResource repeated = await client.PullDeliveriesAsync("alice", 10, pullId, default);

            Assert.Equal(2, repeated.Items.Count);
        }

        [Fact]
        public async Task AMalformedPullIdIsRejected()
        {
            await using WarehouseServerFixture warehouse = await WarehouseServerFixture.StartAsync();

            HttpResponseMessage reply = await warehouse.Client.GetAsync("/subscriptions/alice/deliveries?pullId=abc");

            Assert.Equal(HttpStatusCode.BadRequest, reply.StatusCode);
        }

        [Fact]
        public async Task AnAcknowledgedMessageIsNeverDeliveredAgain()
        {
            await using WarehouseServerFixture warehouse = await WarehouseServerFixture.StartAsync();
            WarehouseClient client = warehouse.TypedClient();
            await client.PutSubscriptionAsync("alice", [Subject], default);
            MessageResource message = NewMessage("hello");
            await client.PutMessageAsync(message, default);
            await client.PullDeliveriesAsync("alice", 10, default);

            AckResultResource acknowledged = await client.AcknowledgeAsync("alice", Guid.Parse(message.MessageId), default);

            Assert.True(acknowledged.Recorded);
            Assert.Empty((await client.PullDeliveriesAsync("alice", 10, default)).Items);
        }

        // A replayed ack is normal when the first reply was lost.
        [Fact]
        public async Task AReplayedAcknowledgementChangesNothing()
        {
            await using WarehouseServerFixture warehouse = await WarehouseServerFixture.StartAsync();
            WarehouseClient client = warehouse.TypedClient();
            await client.PutSubscriptionAsync("alice", [Subject], default);
            MessageResource message = NewMessage("hello");
            await client.PutMessageAsync(message, default);
            await client.PullDeliveriesAsync("alice", 10, default);
            Guid messageId = Guid.Parse(message.MessageId);

            AckResultResource first = await client.AcknowledgeAsync("alice", messageId, default);
            AckResultResource second = await client.AcknowledgeAsync("alice", messageId, default);

            Assert.True(first.Recorded);
            Assert.False(second.Recorded);
        }

        [Fact]
        public async Task ARetryableRejectionDelaysTheRedeliveryInsteadOfDroppingIt()
        {
            await using WarehouseServerFixture warehouse = await WarehouseServerFixture.StartAsync();
            WarehouseClient client = warehouse.TypedClient();
            await client.PutSubscriptionAsync("alice", [Subject], default);
            MessageResource message = NewMessage("hello");
            await client.PutMessageAsync(message, default);
            await client.PullDeliveriesAsync("alice", 10, default);

            await client.RejectAsync(
                "alice",
                Guid.Parse(message.MessageId),
                new NackResource { Reason = "busy", Retryable = true },
                default);

            DeliveryStatusResource status = Assert.Single(
                (await client.GetDeliveryStatusesAsync(Guid.Parse(message.MessageId), default)).Items);
            Assert.Equal("Pending", status.Status);
            Assert.Equal("busy", status.LastError);
        }

        [Fact]
        public async Task ANonRetryableRejectionDeadLettersTheDelivery()
        {
            await using WarehouseServerFixture warehouse = await WarehouseServerFixture.StartAsync();
            WarehouseClient client = warehouse.TypedClient();
            await client.PutSubscriptionAsync("alice", [Subject], default);
            MessageResource message = NewMessage("hello");
            await client.PutMessageAsync(message, default);
            await client.PullDeliveriesAsync("alice", 10, default);

            await client.RejectAsync(
                "alice",
                Guid.Parse(message.MessageId),
                new NackResource { Reason = "malformed", Retryable = false },
                default);

            DeliveryStatusResource status = Assert.Single(
                (await client.GetDeliveryStatusesAsync(Guid.Parse(message.MessageId), default)).Items);
            Assert.Equal("DeadLettered", status.Status);
        }

        // An expired lease makes the delivery due again, which is what gives the
        // at-least-once guarantee when a receiver dies mid handling.
        [Fact]
        public async Task AnExpiredLeaseMakesTheMessageDueAgain()
        {
            await using WarehouseServerFixture warehouse = await WarehouseServerFixture.StartAsync(ackTimeoutMs: 200);
            WarehouseClient client = warehouse.TypedClient();
            await client.PutSubscriptionAsync("alice", [Subject], default);
            await client.PutMessageAsync(NewMessage("hello"), default);
            await client.PullDeliveriesAsync("alice", 10, default);

            await Task.Delay(300);
            DeliveryBatchResource redelivered = await client.PullDeliveriesAsync("alice", 10, default);

            Assert.Equal(2, Assert.Single(redelivered.Items).Attempt);
        }

        // Extending must not spend an attempt: a slow consumer should not be pushed
        // into the dead letter state for being slow.
        [Fact]
        public async Task ExtendingTheLeaseHoldsTheMessageWithoutSpendingAnAttempt()
        {
            await using WarehouseServerFixture warehouse = await WarehouseServerFixture.StartAsync(ackTimeoutMs: 400);
            WarehouseClient client = warehouse.TypedClient();
            await client.PutSubscriptionAsync("alice", [Subject], default);
            MessageResource message = NewMessage("hello");
            await client.PutMessageAsync(message, default);
            await client.PullDeliveriesAsync("alice", 10, default);

            await Task.Delay(250);
            AckResultResource extended = await client.ExtendAsync("alice", Guid.Parse(message.MessageId), default);
            await Task.Delay(250);

            Assert.True(extended.Recorded);
            Assert.Empty((await client.PullDeliveriesAsync("alice", 10, default)).Items);
            DeliveryStatusResource status = Assert.Single(
                (await client.GetDeliveryStatusesAsync(Guid.Parse(message.MessageId), default)).Items);
            Assert.Equal(1, status.Attempts);
        }

        // Three attempts are configured for the test node, the fourth pull gives up.
        [Fact]
        public async Task AMessageThatIsNeverAcknowledgedEndsUpDeadLettered()
        {
            await using WarehouseServerFixture warehouse = await WarehouseServerFixture.StartAsync(ackTimeoutMs: 150);
            WarehouseClient client = warehouse.TypedClient();
            await client.PutSubscriptionAsync("alice", [Subject], default);
            MessageResource message = NewMessage("hello");
            await client.PutMessageAsync(message, default);

            for (int attempt = 0; attempt < 4; attempt++)
            {
                await client.PullDeliveriesAsync("alice", 10, default);
                await Task.Delay(200);
            }

            DeliveryStatusResource status = Assert.Single(
                (await client.GetDeliveryStatusesAsync(Guid.Parse(message.MessageId), default)).Items);
            Assert.Equal("DeadLettered", status.Status);
            Assert.Equal("Max attempts", status.LastError);
        }

        [Fact]
        public async Task TheSourceNodeCanPollWhatHappenedToItsMessage()
        {
            await using WarehouseServerFixture warehouse = await WarehouseServerFixture.StartAsync();
            WarehouseClient client = warehouse.TypedClient();
            await client.PutSubscriptionAsync("alice", [Subject], default);
            await client.PutSubscriptionAsync("bob", [Subject], default);
            MessageResource message = NewMessage("hello");
            await client.PutMessageAsync(message, default);

            DeliveryStatusListResource statuses = await client.GetDeliveryStatusesAsync(
                Guid.Parse(message.MessageId), default);

            Assert.Equal(2, statuses.Items.Count);
            Assert.All(statuses.Items, status => Assert.Equal("Pending", status.Status));
        }

        [Fact]
        public async Task AMessageWithTwoSubscribersIsDeliveredToBoth()
        {
            await using WarehouseServerFixture warehouse = await WarehouseServerFixture.StartAsync();
            WarehouseClient client = warehouse.TypedClient();
            await client.PutSubscriptionAsync("alice", [Subject], default);
            await client.PutSubscriptionAsync("bob", [Subject], default);
            await client.PutMessageAsync(NewMessage("hello"), default);

            DeliveryBatchResource toAlice = await client.PullDeliveriesAsync("alice", 10, default);
            DeliveryBatchResource toBob = await client.PullDeliveriesAsync("bob", 10, default);

            Assert.Equal("hello", Assert.Single(toAlice.Items).Message.Content);
            Assert.Equal("hello", Assert.Single(toBob.Items).Message.Content);
        }

        [Fact]
        public async Task TheBatchSizeIsCappedByTheNode()
        {
            await using WarehouseServerFixture warehouse = await WarehouseServerFixture.StartAsync();
            WarehouseClient client = warehouse.TypedClient();
            await client.PutSubscriptionAsync("alice", [Subject], default);
            for (int index = 0; index < 4; index++)
            {
                await client.PutMessageAsync(NewMessage($"message {index}"), default);
            }

            DeliveryBatchResource batch = await client.PullDeliveriesAsync("alice", 2, default);

            Assert.Equal(2, batch.Items.Count);
        }

    }
}
