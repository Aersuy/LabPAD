namespace http_contracts.Contracts
{
    // Wire format of the data-warehouse node. Every resource is a plain class with
    // settable properties so the same type can be rendered as JSON or as XML
    // (XmlSerializer needs a public parameterless constructor and public setters).
    public class MessageResource
    {
        public string MessageId { get; set; } = string.Empty;
        public string SenderId { get; set; } = string.Empty;
        public DateTime TimeStamp { get; set; }
        public int Version { get; set; } = 1;
        public List<string> Subjects { get; set; } = new();
        public string Content { get; set; } = string.Empty;
    }

    // Reply of PUT /messages/{id}. Duplicate is true when the storage node resent
    // a message id that the warehouse already holds.
    public class StoreResultResource
    {
        public string MessageId { get; set; } = string.Empty;
        public bool Duplicate { get; set; }
        public int TargetReceivers { get; set; }
    }

    // Reply of GET /messages?offset=&limit=. Total is the number of matching
    // messages, so a client can page without guessing when to stop.
    public class MessagePageResource
    {
        public int Offset { get; set; }
        public int Limit { get; set; }
        public int Total { get; set; }
        public List<MessageResource> Items { get; set; } = new();
    }
}
