namespace http_contracts.Contracts
{
    // Body of PUT /subscriptions/{name}: the durable subscription of one receiver.
    // The receiver id is derived from the name, so it survives restarts.
    public class SubscriptionResource
    {
        public string ReceiverName { get; set; } = string.Empty;
        public string ReceiverId { get; set; } = string.Empty;
        public List<string> Subjects { get; set; } = new();
    }
}
