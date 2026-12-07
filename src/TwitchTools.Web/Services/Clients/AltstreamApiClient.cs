using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TwitchTools.Web.Services.Clients;

public sealed class AltstreamApiClient(HttpClient httpClient, ILogger<AltstreamApiClient> logger) : IAltstreamApiClient
{
    // The HttpClient has no timeout of its own because it also carries the SSE stream.
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(15);

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<AltstreamBotTokenInfo?> LookupBotTokenAsync(string botToken, CancellationToken cancellationToken)
    {
        using var timeout = CreateTimeout(cancellationToken);
        using var response = await httpClient.GetAsync(new Uri($"api/v2/auth/bot-token?token={Uri.EscapeDataString(botToken)}", UriKind.Relative), timeout.Token);
        if (!response.IsSuccessStatusCode)
        {
            logger.LogWarning("Altstream bot token lookup failed: {StatusCode}.", response.StatusCode);
            return null;
        }

        var payload = await response.Content.ReadFromJsonAsync<BotTokenLookupResponse>(JsonOptions, timeout.Token);
        var token = payload?.Tokens.FirstOrDefault(x => x.RevokedAt is null && !string.IsNullOrWhiteSpace(x.Channel));
        return token is null ? null : new AltstreamBotTokenInfo(token.Channel!, token.BotName);
    }

    public async Task<bool> SendChatMessageAsync(string channel, string message, string botToken, CancellationToken cancellationToken)
    {
        using var timeout = CreateTimeout(cancellationToken);
        using var request = new HttpRequestMessage(HttpMethod.Post, "api/v2/chat")
        {
            Content = JsonContent.Create(new { channel, message })
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", botToken);

        using var response = await httpClient.SendAsync(request, timeout.Token);
        if (response.IsSuccessStatusCode)
        {
            return true;
        }

        var body = await response.Content.ReadAsStringAsync(timeout.Token);
        logger.LogWarning("Altstream chat send failed for {Channel}: {StatusCode}. Response: {ResponseBody}", channel, response.StatusCode, body);
        return false;
    }

    public async Task<AltstreamActivityResult> GetActivityAsync(string channel, string streamKey, CancellationToken cancellationToken)
    {
        using var timeout = CreateTimeout(cancellationToken);
        // The key goes in a header rather than the documented ?key= so it stays out of URLs and logs.
        using var request = new HttpRequestMessage(HttpMethod.Get, $"api/activity?channel={Uri.EscapeDataString(channel)}&limit=20");
        request.Headers.Add("x-stream-key", streamKey);

        using var response = await httpClient.SendAsync(request, timeout.Token);
        if (!response.IsSuccessStatusCode)
        {
            return new AltstreamActivityResult(false, [], $"Altstream returned {(int)response.StatusCode} {response.ReasonPhrase}.");
        }

        var payload = await response.Content.ReadFromJsonAsync<ActivityResponse>(JsonOptions, timeout.Token);
        var events = (payload?.Events ?? [])
            .Where(x => !string.IsNullOrWhiteSpace(x.Id) && !string.IsNullOrWhiteSpace(x.Type))
            .Select(x => new AltstreamActivityEvent(x.Id!, x.Type!, x.User?.Name, x.User?.Username, x.Timestamp, x.Details))
            .ToArray();
        return new AltstreamActivityResult(true, events, null);
    }

    public async Task<HttpResponseMessage> OpenChatStreamAsync(string channel, string? botToken, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"api/v2/chat/stream?channel={Uri.EscapeDataString(channel)}");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        if (!string.IsNullOrWhiteSpace(botToken))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", botToken);
        }

        var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            var status = response.StatusCode;
            response.Dispose();
            throw new HttpRequestException($"Altstream chat stream for {channel} returned {(int)status}.", null, status);
        }

        return response;
    }

    private static CancellationTokenSource CreateTimeout(CancellationToken cancellationToken)
    {
        var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(RequestTimeout);
        return cts;
    }

    private sealed class BotTokenLookupResponse
    {
        public List<BotTokenItem> Tokens { get; init; } = [];
    }

    private sealed class BotTokenItem
    {
        public string? Channel { get; init; }
        public string? BotName { get; init; }
        public DateTimeOffset? RevokedAt { get; init; }
    }

    private sealed class ActivityResponse
    {
        public List<ActivityItem> Events { get; init; } = [];
    }

    private sealed class ActivityItem
    {
        public string? Id { get; init; }
        public string? Type { get; init; }
        public ActivityUser? User { get; init; }

        [JsonConverter(typeof(LenientDateTimeOffsetConverter))]
        public DateTimeOffset? Timestamp { get; init; }

        public string? Details { get; init; }
    }

    private sealed class ActivityUser
    {
        public string? Username { get; init; }
        public string? Name { get; init; }
    }

    /// <summary>Accepts ISO strings or epoch milliseconds, and yields null rather than throwing.</summary>
    private sealed class LenientDateTimeOffsetConverter : JsonConverter<DateTimeOffset?>
    {
        public override DateTimeOffset? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => reader.TokenType switch
        {
            JsonTokenType.String when reader.TryGetDateTimeOffset(out var value) => value,
            JsonTokenType.Number when reader.TryGetInt64(out var ms) => DateTimeOffset.FromUnixTimeMilliseconds(ms),
            _ => null
        };

        public override void Write(Utf8JsonWriter writer, DateTimeOffset? value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value?.ToString("O"));
    }
}
