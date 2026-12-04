using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WarehouseMcp.Logs
{
    public sealed record LogLine(DateTime TimeUtc, string Service, string Message);

    // Recent log lines of one service. In the cloud every container ships its console
    // output to Google Cloud Logging (the gcplogs Docker driver), tagged with the
    // container name, so Claude can read what a node logged without anyone opening a
    // shell on the VM.
    public interface ILogReader
    {
        bool Configured { get; }
        Task<IReadOnlyList<LogLine>> ReadRecentAsync(
            string service, TimeSpan window, string? contains, int limit, CancellationToken ct);
    }

    // Local runs have no log project: the tool says so instead of failing.
    public sealed class NoLogReader : ILogReader
    {
        public bool Configured => false;

        public Task<IReadOnlyList<LogLine>> ReadRecentAsync(
            string service, TimeSpan window, string? contains, int limit, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<LogLine>>(Array.Empty<LogLine>());
    }

    // Cloud Logging REST API (entries:list). No SDK: the VM's service account token
    // comes from the metadata server, which is all the credentials the server needs,
    // and the service account may only read logs (roles/logging.viewer).
    public sealed class CloudLoggingReader : ILogReader
    {
        public const string DockerLogName = "gcplogs-docker-driver";

        private static readonly Uri EntriesList = new("https://logging.googleapis.com/v2/entries:list");
        private static readonly Uri TokenUri =
            new("http://metadata.google.internal/computeMetadata/v1/instance/service-accounts/default/token");

        private readonly HttpClient _http;
        private readonly string _project;
        private readonly TimeProvider _clock;
        private readonly SemaphoreSlim _tokenLock = new(1, 1);
        private string? _token;
        private DateTimeOffset _tokenExpires;

        public CloudLoggingReader(HttpClient http, string project, TimeProvider clock)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(project);
            _http = http;
            _project = project;
            _clock = clock;
        }

        public bool Configured => true;

        // The Cloud Logging query of one read, pure so it is tested on its own.
        // gcplogs writes the line in jsonPayload.message and the Docker container name
        // ("/dw-1") in jsonPayload.container.name, set by
        // container_name in the compose files; ":" is the has-substring operator.
        public static string BuildFilter(string project, string service, DateTimeOffset since, string? contains)
        {
            string filter =
                $"logName=\"projects/{project}/logs/{DockerLogName}\" " +
                $"AND jsonPayload.container.name=\"/{service}\" " +
                $"AND timestamp>=\"{since.UtcDateTime:yyyy-MM-ddTHH:mm:ss.fffZ}\"";
            if (!string.IsNullOrWhiteSpace(contains))
            {
                string term = contains.Replace("\\", string.Empty).Replace("\"", string.Empty);
                filter += $" AND jsonPayload.message:\"{term}\"";
            }
            return filter;
        }

        public async Task<IReadOnlyList<LogLine>> ReadRecentAsync(
            string service, TimeSpan window, string? contains, int limit, CancellationToken ct)
        {
            var body = new
            {
                resourceNames = new[] { $"projects/{_project}" },
                filter = BuildFilter(_project, service, _clock.GetUtcNow() - window, contains),
                // Newest first, so the page holds the tail; reversed below to read in order.
                orderBy = "timestamp desc",
                pageSize = limit,
            };
            using var request = new HttpRequestMessage(HttpMethod.Post, EntriesList)
            {
                Content = JsonContent.Create(body),
            };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await TokenAsync(ct));
            using HttpResponseMessage reply = await _http.SendAsync(request, ct);
            string text = await reply.Content.ReadAsStringAsync(ct);
            if (!reply.IsSuccessStatusCode)
            {
                throw new HttpRequestException($"Cloud Logging answered {(int)reply.StatusCode}: {text}");
            }
            EntriesPage page = JsonSerializer.Deserialize<EntriesPage>(text) ?? new EntriesPage();
            return (page.Entries ?? [])
                .Select(e => new LogLine(e.Timestamp.UtcDateTime, service, Message(e)))
                .Reverse()
                .ToList();
        }

        private static string Message(Entry entry)
        {
            if (entry.JsonPayload is JsonElement payload && payload.ValueKind == JsonValueKind.Object
                && payload.TryGetProperty("message", out JsonElement data))
            {
                return (data.GetString() ?? string.Empty).TrimEnd();
            }
            return (entry.TextPayload ?? entry.JsonPayload?.ToString() ?? string.Empty).TrimEnd();
        }

        private async Task<string> TokenAsync(CancellationToken ct)
        {
            await _tokenLock.WaitAsync(ct);
            try
            {
                if (_token is null || _clock.GetUtcNow() >= _tokenExpires)
                {
                    using var request = new HttpRequestMessage(HttpMethod.Get, TokenUri);
                    request.Headers.Add("Metadata-Flavor", "Google");
                    using HttpResponseMessage reply = await _http.SendAsync(request, ct);
                    reply.EnsureSuccessStatusCode();
                    Token token = (await reply.Content.ReadFromJsonAsync<Token>(ct))!;
                    _token = token.AccessToken;
                    // Renewed a minute early, so a call never leaves with a token about to expire.
                    _tokenExpires = _clock.GetUtcNow().AddSeconds(Math.Max(0, token.ExpiresIn - 60));
                }
                return _token;
            }
            finally
            {
                _tokenLock.Release();
            }
        }

        private sealed class Token
        {
            [JsonPropertyName("access_token")] public string AccessToken { get; set; } = string.Empty;
            [JsonPropertyName("expires_in")] public int ExpiresIn { get; set; }
        }

        private sealed class EntriesPage
        {
            [JsonPropertyName("entries")] public List<Entry>? Entries { get; set; }
        }

        private sealed class Entry
        {
            [JsonPropertyName("timestamp")] public DateTimeOffset Timestamp { get; set; }
            [JsonPropertyName("textPayload")] public string? TextPayload { get; set; }
            [JsonPropertyName("jsonPayload")] public JsonElement? JsonPayload { get; set; }
        }
    }
}
