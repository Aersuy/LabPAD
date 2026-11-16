using http_contracts.Configuration;
using shared.Identity;

namespace receiversHttp
{
    // Identity and polling behaviour of one receiver.
    public sealed class ReceiverSettings
    {
        public required string Name { get; init; }
        public required Guid ReceiverId { get; init; }
        public required IReadOnlyList<string> Subjects { get; init; }
        public required string EffectsPath { get; init; }

        // How long to wait before asking again when the warehouse had nothing due.
        public required TimeSpan IdlePollInterval { get; init; }
        public required TimeSpan ErrorPollInterval { get; init; }
        public required TimeSpan LeaseExtendInterval { get; init; }
        public required int BatchSize { get; init; }

        public static ReceiverSettings Create(
            string? name, IReadOnlyList<string> subjects, EnvironmentReader environment)
        {
            ArgumentNullException.ThrowIfNull(environment);
            string normalized = ReceiverIdentity.NormalizeName(name);
            return new ReceiverSettings
            {
                Name = normalized,
                ReceiverId = ReceiverIdentity.FromName(normalized),
                Subjects = RequireSubjects(subjects),
                EffectsPath = ResolveEffectsPath(normalized, environment),
                IdlePollInterval = environment.Milliseconds("RECEIVER_POLL_MS", TimeSpan.FromSeconds(1)),
                ErrorPollInterval = environment.Milliseconds("RECEIVER_ERROR_POLL_MS", TimeSpan.FromSeconds(3)),
                LeaseExtendInterval = environment.Milliseconds("RECEIVER_EXTEND_MS", TimeSpan.FromSeconds(10)),
                BatchSize = environment.Integer("RECEIVER_BATCH_SIZE", 10),
            };
        }

        // The subjects as the environment or the console spells them: "orders, billing".
        public static IReadOnlyList<string> ParseSubjects(string? raw) =>
            RequireSubjects(
                (raw ?? string.Empty)
                    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .ToList());

        // The log file carries the receiver name for the same reason the effect file
        // does: several receivers run side by side, and an append holds the file
        // against the other processes. An explicit path still wins, for a single run.
        public static string ResolveLogPath(string? name, EnvironmentReader environment)
        {
            ArgumentNullException.ThrowIfNull(environment);
            string configured = environment.Text("RECEIVER_LOG_PATH", string.Empty);
            if (configured.Length > 0)
            {
                return configured;
            }
            return InDirectory(
                environment.Text("RECEIVER_LOG_DIR", string.Empty),
                $"receiver-http-{ReceiverIdentity.NormalizeName(name)}.log");
        }

        private static IReadOnlyList<string> RequireSubjects(IReadOnlyList<string> subjects)
        {
            ArgumentNullException.ThrowIfNull(subjects);
            if (subjects.Count == 0)
            {
                throw new InvalidDataException("At least one subject is required");
            }
            return subjects;
        }

        // Every receiver keeps its own effect file: the same message legitimately
        // reaches several subscribers, so deduplication is per receiver, not global.
        private static string ResolveEffectsPath(string name, EnvironmentReader environment) =>
            InDirectory(environment.Text("RECEIVER_EFFECTS_DIR", string.Empty), $"effects-http-{name}.log");

        private static string InDirectory(string directory, string file) =>
            directory.Length == 0 ? file : Path.Combine(directory, file);
    }
}
