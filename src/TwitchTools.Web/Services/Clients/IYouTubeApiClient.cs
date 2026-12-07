namespace TwitchTools.Web.Services.Clients;

public interface IYouTubeApiClient
{
    Task<YouTubeTokenValidationResult> ValidateAccessTokenAsync(string accessToken, CancellationToken cancellationToken);

    Task<YouTubeTokenRefreshResult> RefreshAccessTokenAsync(
        string refreshToken,
        string clientId,
        string clientSecret,
        CancellationToken cancellationToken);

    Task<YouTubeChannelInfo?> GetChannelAsync(YouTubeAuthContext authContext, CancellationToken cancellationToken);

    Task<YouTubeLiveBroadcastInfo?> GetActiveLiveBroadcastAsync(YouTubeAuthContext authContext, CancellationToken cancellationToken);

    Task<YouTubeChatMessagesResult> GetLiveChatMessagesAsync(
        string liveChatId,
        string? pageToken,
        YouTubeAuthContext authContext,
        CancellationToken cancellationToken);

    Task<bool> SendLiveChatMessageAsync(
        string liveChatId,
        string message,
        YouTubeAuthContext authContext,
        CancellationToken cancellationToken);

    Task<bool> DeleteLiveChatMessageAsync(
        string messageId,
        YouTubeAuthContext authContext,
        CancellationToken cancellationToken);

    /// <summary>Bans a channel from the live chat; a duration makes it a temporary ban (timeout).</summary>
    Task<bool> BanLiveChatUserAsync(
        string liveChatId,
        string channelId,
        int? durationSeconds,
        YouTubeAuthContext authContext,
        CancellationToken cancellationToken);
}

public sealed record YouTubeAuthContext(string AccessToken);

public sealed record YouTubeTokenValidationResult(
    bool IsValid,
    int? ExpiresInSeconds,
    string? Scope,
    string? ErrorMessage);

public sealed record YouTubeTokenRefreshResult(
    bool IsSuccess,
    string? AccessToken,
    string? RefreshToken,
    int? ExpiresInSeconds,
    string? ErrorMessage);

public sealed record YouTubeChannelInfo(string ChannelId, string? Title);

public sealed record YouTubeLiveBroadcastInfo(string VideoId, string LiveChatId, string? Title);

public sealed record YouTubeChatMessage(
    string MessageId,
    string? AuthorChannelId,
    string? AuthorDisplayName,
    string MessageText,
    DateTimeOffset? PublishedAtUtc,
    string Type = YouTubeChatMessageTypes.Text,
    YouTubeChatEventDetails? EventDetails = null);

/// <summary>liveChatMessage snippet.type values this app handles.</summary>
public static class YouTubeChatMessageTypes
{
    public const string Text = "textMessageEvent";
    public const string SuperChat = "superChatEvent";
    public const string SuperSticker = "superStickerEvent";
    public const string NewSponsor = "newSponsorEvent";
    public const string MemberMilestone = "memberMilestoneChatEvent";
    public const string MembershipGifting = "membershipGiftingEvent";

    public static bool IsEvent(string type) =>
        type is SuperChat or SuperSticker or NewSponsor or MemberMilestone or MembershipGifting;
}

/// <summary>Details from the snippet's *Details object for paid and membership events.</summary>
public sealed record YouTubeChatEventDetails(
    string? AmountDisplay,
    string? UserComment,
    string? MemberLevelName,
    int? MemberMonths,
    int? GiftCount);

public sealed record YouTubeChatMessagesResult(
    bool IsSuccess,
    IReadOnlyList<YouTubeChatMessage> Messages,
    string? NextPageToken,
    int? PollingIntervalMillis,
    string? ErrorMessage);
