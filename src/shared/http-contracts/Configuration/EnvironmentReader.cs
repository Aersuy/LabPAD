using System.Globalization;

namespace http_contracts.Configuration
{
    // Typed access to configuration values. The process environment is read once,
    // at the application boundary, and handed to this reader, so settings parsing
    // stays deterministic and testable.
    public sealed class EnvironmentReader
    {
        private readonly IReadOnlyDictionary<string, string?> _values;

        public EnvironmentReader(IReadOnlyDictionary<string, string?> values)
        {
            ArgumentNullException.ThrowIfNull(values);
            _values = values;
        }

        public static EnvironmentReader FromProcess()
        {
            var values = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
            foreach (System.Collections.DictionaryEntry entry in Environment.GetEnvironmentVariables())
            {
                values[(string)entry.Key] = entry.Value as string;
            }
            return new EnvironmentReader(values);
        }

        public string Text(string name, string fallback)
        {
            string? raw = Raw(name);
            return string.IsNullOrWhiteSpace(raw) ? fallback : raw.Trim();
        }

        public int Integer(string name, int fallback)
        {
            string? raw = Raw(name);
            if (string.IsNullOrWhiteSpace(raw))
            {
                return fallback;
            }
            if (!int.TryParse(raw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int value))
            {
                throw new InvalidDataException($"{name} is not an integer: '{raw}'");
            }
            return value;
        }

        public double Number(string name, double fallback)
        {
            string? raw = Raw(name);
            if (string.IsNullOrWhiteSpace(raw))
            {
                return fallback;
            }
            if (!double.TryParse(raw.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double value))
            {
                throw new InvalidDataException($"{name} is not a number: '{raw}'");
            }
            return value;
        }

        public TimeSpan Milliseconds(string name, TimeSpan fallback) =>
            TimeSpan.FromMilliseconds(Integer(name, (int)fallback.TotalMilliseconds));

        // Comma separated list, empty entries dropped.
        public IReadOnlyList<string> List(string name) =>
            Text(name, string.Empty)
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .ToList();

        private string? Raw(string name)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
            return _values.TryGetValue(name, out string? value) ? value : null;
        }
    }
}
