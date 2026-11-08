using http_contracts.Contracts;

namespace providersHttp
{
    // Console prompts of the sender, kept out of HttpSender so the send logic does
    // not mix a user interface with the warehouse protocol.
    public sealed class SenderConsole
    {
        public List<string> ReadSubjects()
        {
            Console.WriteLine("Give subjects (comma separated)");
            return (Console.ReadLine() ?? string.Empty)
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .ToList();
        }

        public string ReadContent()
        {
            Console.WriteLine("Give content");
            return Console.ReadLine() ?? string.Empty;
        }

        public bool AskAnother() => Ask("Send another message? (y/n)");

        public bool AskDeliveryStatus() => Ask("Show the delivery state of this message? (y/n)");

        public void WriteStatuses(DeliveryStatusListResource statuses)
        {
            Console.WriteLine($"Deliveries of {statuses.MessageId}: {statuses.Items.Count}");
            foreach (DeliveryStatusResource status in statuses.Items)
            {
                Console.WriteLine($"  {status.ReceiverId} {status.Status} attempts={status.Attempts} {status.LastError}");
            }
        }

        private static bool Ask(string prompt)
        {
            Console.WriteLine(prompt);
            return string.Equals(Console.ReadLine(), "y", StringComparison.OrdinalIgnoreCase);
        }
    }
}
