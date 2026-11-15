namespace LoadTest
{
    // State of the faulted node (dw-1) during a scenario.
    public enum NodeCondition
    {
        Healthy,
        // Answers, but after a delay longer than the proxy timeout.
        Slow,
        // Answers 503 to every request.
        Unavailable,
    }

    // One measured configuration of the running stack.
    public sealed record Scenario(string Name, NodeCondition Node, bool CacheEnabled)
    {
        // Healthy first, so the comparison starts from a clean reference, and each node
        // condition is measured with and without the proxy cache.
        public static IReadOnlyList<Scenario> All { get; } =
        [
            new("healthy-cache", NodeCondition.Healthy, true),
            new("healthy-nocache", NodeCondition.Healthy, false),
            new("slow-cache", NodeCondition.Slow, true),
            new("slow-nocache", NodeCondition.Slow, false),
            new("down-cache", NodeCondition.Unavailable, true),
            new("down-nocache", NodeCondition.Unavailable, false),
        ];

        public static Scenario Parse(string name) =>
            All.SingleOrDefault(scenario => string.Equals(scenario.Name, name.Trim(), StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidDataException(
                $"Unknown scenario '{name}', use one of: {string.Join(", ", All.Select(scenario => scenario.Name))}");
    }
}
