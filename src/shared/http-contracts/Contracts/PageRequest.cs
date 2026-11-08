namespace http_contracts.Contracts
{
    // Validated offset/limit pair of GET /messages?offset=&limit=.
    // Clamping silently would hide a client bug, so bad values are rejected.
    public readonly record struct PageRequest
    {
        public const int DefaultLimit = 20;
        public const int MaxLimit = 100;

        public int Offset { get; }
        public int Limit { get; }

        private PageRequest(int offset, int limit)
        {
            Offset = offset;
            Limit = limit;
        }

        public static PageRequest Create(int? offset, int? limit)
        {
            int resolvedOffset = offset ?? 0;
            int resolvedLimit = limit ?? DefaultLimit;
            if (resolvedOffset < 0)
            {
                throw new InvalidDataException("offset must be zero or greater");
            }
            if (resolvedLimit < 1 || resolvedLimit > MaxLimit)
            {
                throw new InvalidDataException($"limit must be between 1 and {MaxLimit}");
            }
            return new PageRequest(resolvedOffset, resolvedLimit);
        }
    }
}
