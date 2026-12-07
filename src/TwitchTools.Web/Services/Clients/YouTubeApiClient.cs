using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;
using TwitchTools.Web.Options;

namespace TwitchTools.Web.Services.Clients;

public sealed class YouTubeApiClient(
    HttpClient httpClient,
    IOptions<YouTubeOptions> youTubeOptions,
    ILogger<YouTubeApiClient> logger) : IYouTubeApiClient
{
    private static readonly JsonSerializerOptions YouTubeJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public async Task<YouTubeTokenValidationResult> ValidateAccessTokenAsync(string accessToken, CancellationToken cancellationToken)
    {
        var options = youTubeOptions.Value;
        var requestUri = new Uri($"{options.TokenInfoUri}?access_token={Uri.EscapeDataString(accessToken)}", UriKind.Absolute);
        using var response = await httpClient.GetAsync(requestUri, cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            var errorBody = await response.Content.ReadAsStringAsync(cancellationToken);
            return new YouTubeTokenValidationResult(false, null, null, errorBody);
        }

        await using var contentStream = await response.Content.ReadAsStreamAsync(cancellationToken);
        var payload = await JsonSerializer.DeserializeAsync<YouTubeTokenInfoResponse>(
            contentStream,
            YouTubeJsonOptions,
            cancellationToken: cancellationToken);

        return new YouTubeTokenValidationResult(true, payload?.ExpiresIn, payload?.Scope, null);
    }

    public async Task<YouTubeTokenRefreshResult> RefreshAccessTokenAsync(
        string refreshToken,
        string clientId,
        string clientSecret,
        CancellationToken cancellationToken)
    {
        var options = youTubeOptions.Value;
        using var request = new HttpRequestMessage(HttpMethod.Post, options.TokenUri)
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "refresh_token",
                ["refresh_token"] = refreshToken,
                ["client_id"] = clientId,
                ["client_secret"] = clientSecret
            })
        };

        using var response = await httpClient.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            var errorBody = await response.Content.ReadAsStringAsync(cancellationToken);
            return new YouTubeTokenRefreshResult(false, null, null, null, errorBody);
        }

        await using var contentStream = await response.Content.ReadAsStreamAsync(cancellationToken);
        var payload = await JsonSerializer.DeserializeAsync<YouTubeTokenRefreshResponse>(
            contentStream,
            YouTubeJsonOptions,
            cancellationToken: cancellationToken);

        // Google typically does not re-issue a refresh token on a refresh_token grant; callers
        // should keep the existing refresh token when this comes back null.
        return new YouTubeTokenRefreshResult(true, payload?.AccessToken, payload?.RefreshToken, payload?.ExpiresIn, null);
    }

    public async Task<YouTubeChannelInfo?> GetChannelAsync(YouTubeAuthContext authContext, CancellationToken cancellationToken)
    {
        using var request = CreateRequest(HttpMethod.Get, "channels?part=snippet&mine=true", authContext);
        using var response = await httpClient.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            var errorBody = await response.Content.ReadAsStringAsync(cancellationToken);
            logger.LogWarning("YouTube channel lookup failed: {StatusCode}. Response: {ResponseBody}", response.StatusCode, errorBody);
            return null;
        }

        await using var contentStream = await response.Content.ReadAsStreamAsync(cancellationToken);
        var payload = await JsonSerializer.DeserializeAsync<YouTubeListEnvelope<YouTubeChannelItem>>(
            contentStream,
            YouTubeJsonOptions,
            cancellationToken: cancellationToken);
        var channel = payload?.Items.FirstOrDefault();
        if (channel is null || string.IsNullOrWhiteSpace(channel.Id))
        {
            return null;
        }

        return new YouTubeChannelInfo(channel.Id, channel.Snippet?.Title);
    }

    public async Task<YouTubeLiveBroadcastInfo?> GetActiveLiveBroadcastAsync(YouTubeAuthContext authContext, CancellationToken cancellationToken)
    {
        using var request = CreateRequest(
            HttpMethod.Get,
            "liveBroadcasts?part=snippet&broadcastStatus=active&broadcastType=all&mine=true",
            authContext);

        using var response = await httpClient.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            var errorBody = await response.Content.ReadAsStringAsync(cancellationToken);
            logger.LogWarning("YouTube live broadcast lookup failed: {StatusCode}. Response: {ResponseBody}", response.StatusCode, errorBody);
            return null;
        }

        await using var contentStream = await response.Content.ReadAsStreamAsync(cancellationToken);
        var payload = await JsonSerializer.DeserializeAsync<YouTubeListEnvelope<YouTubeLiveBroadcastItem>>(
            contentStream,
            YouTubeJsonOptions,
            cancellationToken: cancellationToken);
        var broadcast = payload?.Items.FirstOrDefault();
        if (broadcast is null || string.IsNullOrWhiteSpace(broadcast.Id) || string.IsNullOrWhiteSpace(broadcast.Snippet?.LiveChatId))
        {
            return null;
        }

        return new YouTubeLiveBroadcastInfo(broadcast.Id, broadcast.Snippet.LiveChatId, broadcast.Snippet.Title);
    }

    public async Task<YouTubeChatMessagesResult> GetLiveChatMessagesAsync(
        string liveChatId,
        string? pageToken,
        YouTubeAuthContext authContext,
        CancellationToken cancellationToken)
    {
        var url = $"liveChat/messages?part=snippet,authorDetails&liveChatId={Uri.EscapeDataString(liveChatId)}";
        if (!string.IsNullOrWhiteSpace(pageToken))
        {
            url += $"&pageToken={Uri.EscapeDataString(pageToken)}";
        }

        using var request = CreateRequest(HttpMethod.Get, url, authContext);
        using var response = await httpClient.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            var errorBody = await response.Content.ReadAsStringAsync(cancellationToken);
            logger.LogWarning(
                "YouTube live chat message poll failed for {LiveChatId}: {StatusCode}. Response: {ResponseBody}",
                liveChatId,
                response.StatusCode,
                errorBody);
            return new YouTubeChatMessagesResult(false, [], null, null, errorBody);
        }

        await using var contentStream = await response.Content.ReadAsStreamAsync(cancellationToken);
        var payload = await JsonSerializer.DeserializeAsync<YouTubeLiveChatMessagesResponse>(
            contentStream,
            YouTubeJsonOptions,
            cancellationToken: cancellationToken);

        // Text messages need a body; paid and membership events are kept even without one (a super
        // sticker or a gift has no text). Other types (deletions, bans, tombstones) are dropped.
        var messages = (payload?.Items ?? [])
            .Where(x => !string.IsNullOrWhiteSpace(x.Id) && x.Snippet is not null)
            .Select(x => (Item: x, Type: x.Snippet!.Type ?? YouTubeChatMessageTypes.Text))
            .Where(x => YouTubeChatMessageTypes.IsEvent(x.Type)
                || (x.Type == YouTubeChatMessageTypes.Text && !string.IsNullOrWhiteSpace(x.Item.Snippet!.DisplayMessage)))
            .Select(x => new YouTubeChatMessage(
                x.Item.Id!,
                x.Item.AuthorDetails?.ChannelId,
                x.Item.AuthorDetails?.DisplayName,
                x.Item.Snippet!.DisplayMessage ?? string.Empty,
                x.Item.Snippet.PublishedAt,
                x.Type,
                YouTubeChatMessageTypes.IsEvent(x.Type) ? ToEventDetails(x.Item.Snippet) : null))
            .ToArray();

        return new YouTubeChatMessagesResult(true, messages, payload?.NextPageToken, payload?.PollingIntervalMillis, null);
    }

    public async Task<bool> SendLiveChatMessageAsync(
        string liveChatId,
        string message,
        YouTubeAuthContext authContext,
        CancellationToken cancellationToken)
    {
        using var request = CreateRequest(HttpMethod.Post, "liveChat/messages?part=snippet", authContext);
        request.Content = new StringContent(
            JsonSerializer.Serialize(new
            {
                snippet = new
                {
                    liveChatId,
                    type = "textMessageEvent",
                    textMessageDetails = new { messageText = message }
                }
            }),
            Encoding.UTF8,
            "application/json");

        using var response = await httpClient.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            var errorBody = await response.Content.ReadAsStringAsync(cancellationToken);
            logger.LogWarning(
                "YouTube live chat message send failed for {LiveChatId}: {StatusCode}. Response: {ResponseBody}",
                liveChatId,
                response.StatusCode,
                errorBody);
            return false;
        }

        return true;
    }

    public async Task<bool> DeleteLiveChatMessageAsync(
        string messageId,
        YouTubeAuthContext authContext,
        CancellationToken cancellationToken)
    {
        using var request = CreateRequest(HttpMethod.Delete, $"liveChat/messages?id={Uri.EscapeDataString(messageId)}", authContext);
        return await SendModerationRequestAsync(request, "delete live chat message", messageId, cancellationToken);
    }

    public async Task<bool> BanLiveChatUserAsync(
        string liveChatId,
        string channelId,
        int? durationSeconds,
        YouTubeAuthContext authContext,
        CancellationToken cancellationToken)
    {
        using var request = CreateRequest(HttpMethod.Post, "liveChat/bans?part=snippet", authContext);
        request.Content = new StringContent(
            JsonSerializer.Serialize(new
            {
                snippet = durationSeconds.HasValue
                    ? (object)new
                    {
                        liveChatId,
                        type = "temporary",
                        banDurationSeconds = durationSeconds.Value,
                        bannedUserDetails = new { channelId }
                    }
                    : new
                    {
                        liveChatId,
                        type = "permanent",
                        bannedUserDetails = new { channelId }
                    }
            }),
            Encoding.UTF8,
            "application/json");

        return await SendModerationRequestAsync(request, durationSeconds.HasValue ? "timeout" : "ban", channelId, cancellationToken);
    }

    private async Task<bool> SendModerationRequestAsync(
        HttpRequestMessage request,
        string action,
        string targetId,
        CancellationToken cancellationToken)
    {
        using var response = await httpClient.SendAsync(request, cancellationToken);
        if (response.IsSuccessStatusCode)
        {
            return true;
        }

        var errorBody = await response.Content.ReadAsStringAsync(cancellationToken);
        logger.LogWarning(
            "YouTube {Action} failed for {TargetId}: {StatusCode}. Response: {ResponseBody}",
            action,
            targetId,
            response.StatusCode,
            errorBody);
        return false;
    }

    private static HttpRequestMessage CreateRequest(HttpMethod method, string relativePath, YouTubeAuthContext authContext)
    {
        var request = new HttpRequestMessage(method, relativePath);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", authContext.AccessToken);
        return request;
    }

    private sealed class YouTubeTokenInfoResponse
    {
        [JsonPropertyName("scope")]
        public string? Scope { get; init; }

        [JsonPropertyName("expires_in")]
        public int? ExpiresIn { get; init; }
    }

    private sealed class YouTubeTokenRefreshResponse
    {
        [JsonPropertyName("access_token")]
        public string? AccessToken { get; init; }

        [JsonPropertyName("refresh_token")]
        public string? RefreshToken { get; init; }

        [JsonPropertyName("expires_in")]
        public int? ExpiresIn { get; init; }
    }

    private sealed class YouTubeListEnvelope<T>
    {
        [JsonPropertyName("items")]
        public List<T> Items { get; init; } = [];
    }

    private sealed class YouTubeChannelItem
    {
        [JsonPropertyName("id")]
        public string? Id { get; init; }

        [JsonPropertyName("snippet")]
        public YouTubeChannelSnippet? Snippet { get; init; }
    }

    private sealed class YouTubeChannelSnippet
    {
        [JsonPropertyName("title")]
        public string? Title { get; init; }
    }

    private sealed class YouTubeLiveBroadcastItem
    {
        [JsonPropertyName("id")]
        public string? Id { get; init; }

        [JsonPropertyName("snippet")]
        public YouTubeLiveBroadcastSnippet? Snippet { get; init; }
    }

    private sealed class YouTubeLiveBroadcastSnippet
    {
        [JsonPropertyName("title")]
        public string? Title { get; init; }

        [JsonPropertyName("liveChatId")]
        public string? LiveChatId { get; init; }
    }

    private sealed class YouTubeLiveChatMessagesResponse
    {
        [JsonPropertyName("items")]
        public List<YouTubeLiveChatMessageItem> Items { get; init; } = [];

        [JsonPropertyName("nextPageToken")]
        public string? NextPageToken { get; init; }

        [JsonPropertyName("pollingIntervalMillis")]
        public int? PollingIntervalMillis { get; init; }
    }

    private sealed class YouTubeLiveChatMessageItem
    {
        [JsonPropertyName("id")]
        public string? Id { get; init; }

        [JsonPropertyName("snippet")]
        public YouTubeLiveChatMessageSnippet? Snippet { get; init; }

        [JsonPropertyName("authorDetails")]
        public YouTubeLiveChatAuthorDetails? AuthorDetails { get; init; }
    }

    private static YouTubeChatEventDetails ToEventDetails(YouTubeLiveChatMessageSnippet snippet) => new(
        snippet.SuperChatDetails?.AmountDisplayString ?? snippet.SuperStickerDetails?.AmountDisplayString,
        snippet.SuperChatDetails?.UserComment ?? snippet.MemberMilestoneChatDetails?.UserComment,
        snippet.NewSponsorDetails?.MemberLevelName ?? snippet.MemberMilestoneChatDetails?.MemberLevelName ?? snippet.MembershipGiftingDetails?.GiftMembershipsLevelName,
        snippet.MemberMilestoneChatDetails?.MemberMonth,
        snippet.MembershipGiftingDetails?.GiftMembershipsCount);

    private sealed class YouTubeLiveChatMessageSnippet
    {
        [JsonPropertyName("type")]
        public string? Type { get; init; }

        [JsonPropertyName("displayMessage")]
        public string? DisplayMessage { get; init; }

        [JsonPropertyName("publishedAt")]
        public DateTimeOffset? PublishedAt { get; init; }

        [JsonPropertyName("superChatDetails")]
        public YouTubeSuperChatDetails? SuperChatDetails { get; init; }

        [JsonPropertyName("superStickerDetails")]
        public YouTubeSuperChatDetails? SuperStickerDetails { get; init; }

        [JsonPropertyName("newSponsorDetails")]
        public YouTubeMembershipDetails? NewSponsorDetails { get; init; }

        [JsonPropertyName("memberMilestoneChatDetails")]
        public YouTubeMembershipDetails? MemberMilestoneChatDetails { get; init; }

        [JsonPropertyName("membershipGiftingDetails")]
        public YouTubeMembershipGiftingDetails? MembershipGiftingDetails { get; init; }
    }

    private sealed class YouTubeSuperChatDetails
    {
        [JsonPropertyName("amountDisplayString")]
        public string? AmountDisplayString { get; init; }

        [JsonPropertyName("userComment")]
        public string? UserComment { get; init; }
    }

    private sealed class YouTubeMembershipDetails
    {
        [JsonPropertyName("memberLevelName")]
        public string? MemberLevelName { get; init; }

        [JsonPropertyName("memberMonth")]
        public int? MemberMonth { get; init; }

        [JsonPropertyName("userComment")]
        public string? UserComment { get; init; }
    }

    private sealed class YouTubeMembershipGiftingDetails
    {
        [JsonPropertyName("giftMembershipsCount")]
        public int? GiftMembershipsCount { get; init; }

        [JsonPropertyName("giftMembershipsLevelName")]
        public string? GiftMembershipsLevelName { get; init; }
    }

    private sealed class YouTubeLiveChatAuthorDetails
    {
        [JsonPropertyName("channelId")]
        public string? ChannelId { get; init; }

        [JsonPropertyName("displayName")]
        public string? DisplayName { get; init; }
    }
}
