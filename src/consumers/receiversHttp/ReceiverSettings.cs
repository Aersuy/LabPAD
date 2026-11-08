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
        private static string ResolveEffectsPath(string name, EnvironmentReader environment)
        {
            string directory = environment.Text("RECEIVER_EFFECTS_DIR", string.Empty);
            return directory.Length == 0
                ? $"effects-http-{name}.log"
                : Path.Combine(directory, $"effects-http-{name}.log");
        }
    }
}
