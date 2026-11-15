using http_contracts.Contracts;
using System.Net.Http.Headers;

namespace http_contracts.Client
{
    // Typed client for the warehouse API, used by the storage nodes, the receivers and
    // the load generator. It is pointed at the proxy, not at a warehouse node: which
    // node answers is the proxy's decision and stays invisible here.
    public sealed class WarehouseClient
    {
        private readonly HttpClient _http;
        private readonly WarehouseFormat _format;

        public WarehouseClient(HttpClient http, WarehouseFormat format)
        {
            ArgumentNullException.ThrowIfNull(http);
            _http = http;
            _format = format;
        }

        public async Task<StoreResultResource> PutMessageAsync(MessageResource message, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(message);
            return await SendAsync<StoreResultResource>(
                HttpMethod.Put, $"/messages/{message.MessageId}", message, ct);
        }

        // Null means the warehouse has no such message, which is an expected answer
        // and not a failure.
        public async Task<MessageResource?> GetMessageAsync(Guid messageId, CancellationToken ct)
        {
            using HttpResponseMessage reply = await _http.SendAsync(
                BuildRequest<object>(HttpMethod.Get, $"/messages/{messageId}", null), ct);
            if (reply.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                return null;
            }
            return await ReadAsync<MessageResource>(reply, ct);
        }

        public Task<MessagePageResource> GetMessagesAsync(
            string? subject, int offset, int limit, CancellationToken ct) =>
            SendAsync<MessagePageResource>(HttpMethod.Get, PageUri(subject, offset, limit), (object?)null, ct);

        public Task<DeliveryStatusListResource> GetDeliveryStatusesAsync(Guid messageId, CancellationToken ct) =>
            SendAsync<DeliveryStatusListResource>(HttpMethod.Get, $"/messages/{messageId}/deliveries", (object?)null, ct);

        public Task<SubscriptionResource> PutSubscriptionAsync(
            string receiverName, IReadOnlyList<string> subjects, CancellationToken ct) =>
            SendAsync<SubscriptionResource>(
                HttpMethod.Put,
                $"/subscriptions/{Uri.EscapeDataString(receiverName)}",
                new SubscriptionResource { ReceiverName = receiverName, Subjects = subjects.ToList() },
                ct);

        public Task<DeliveryBatchResource> PullDeliveriesAsync(string receiverName, int limit, CancellationToken ct) =>
            PullDeliveriesAsync(receiverName, limit, null, ct);

        // Repeating a pull with the same pullId returns the deliveries it leased instead
        // of new ones, so a pull whose reply was lost can be retried without losing them.
        public Task<DeliveryBatchResource> PullDeliveriesAsync(
            string receiverName, int limit, Guid? pullId, CancellationToken ct)
        {
            string uri = $"{DeliveriesUri(receiverName)}?limit={limit}";
            if (pullId is Guid id)
            {
                uri += $"&pullId={id}";
            }
            return SendAsync<DeliveryBatchResource>(HttpMethod.Get, uri, (object?)null, ct);
        }

        public Task<AckResultResource> AcknowledgeAsync(string receiverName, Guid messageId, CancellationToken ct) =>
            SendAsync<AckResultResource>(
                HttpMethod.Post, $"{DeliveriesUri(receiverName)}/{messageId}/ack", (object?)null, ct);

        public Task<AckResultResource> RejectAsync(
            string receiverName, Guid messageId, NackResource nack, CancellationToken ct) =>
            SendAsync<AckResultResource>(
                HttpMethod.Post, $"{DeliveriesUri(receiverName)}/{messageId}/nack", nack, ct);

        public Task<AckResultResource> ExtendAsync(string receiverName, Guid messageId, CancellationToken ct) =>
            SendAsync<AckResultResource>(
                HttpMethod.Post, $"{DeliveriesUri(receiverName)}/{messageId}/extend", (object?)null, ct);

        private static string DeliveriesUri(string receiverName) =>
            $"/subscriptions/{Uri.EscapeDataString(receiverName)}/deliveries";

        private static string PageUri(string? subject, int offset, int limit)
        {
            string query = $"offset={offset}&limit={limit}";
            return string.IsNullOrWhiteSpace(subject)
                ? $"/messages?{query}"
                : $"/messages?subject={Uri.EscapeDataString(subject)}&{query}";
        }

        private async Task<TReply> SendAsync<TReply>(
            HttpMethod method, string uri, object? body, CancellationToken ct)
        {
            using HttpResponseMessage reply = await _http.SendAsync(BuildRequest(method, uri, body), ct);
            return await ReadAsync<TReply>(reply, ct);
        }

        private HttpRequestMessage BuildRequest<TBody>(HttpMethod method, string uri, TBody? body)
        {
            var request = new HttpRequestMessage(method, uri);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(ResourceSerializer.MediaType(_format)));
            if (body is not null)
            {
                request.Content = new ByteArrayContent(ResourceSerializer.Serialize(body, _format));
                request.Content.Headers.ContentType = new MediaTypeHeaderValue(ResourceSerializer.MediaType(_format));
            }
            return request;
        }

        private async Task<TReply> ReadAsync<TReply>(HttpResponseMessage reply, CancellationToken ct)
        {
            byte[] payload = await reply.Content.ReadAsByteArrayAsync(ct);
            if (!reply.IsSuccessStatusCode)
            {
                throw new WarehouseRequestException((int)reply.StatusCode, Describe(payload));
            }
            return ResourceSerializer.Deserialize<TReply>(payload, _format);
        }

        // The error body is best effort: a proxy that refuses on its own behalf may
        // answer in a shape the client did not ask for.
        private string Describe(byte[] payload)
        {
            try
            {
                return ResourceSerializer.Deserialize<ErrorResource>(payload, _format).Detail;
            }
            catch (InvalidDataException)
            {
                return System.Text.Encoding.UTF8.GetString(payload);
            }
        }
    }
}
