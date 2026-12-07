namespace TwitchTools.Web.Domain;

public sealed class Streamer
{
    public Guid Id { get; set; }
    public string OwnerSubject { get; set; } = string.Empty;
    public string? OwnerEmail { get; set; }
    public string TwitchUserId { get; set; } = string.Empty;
    public string TwitchStreamerAccessToken { get; set; } = string.Empty;
    public string? TwitchStreamerRefreshToken { get; set; }
    public string? TwitchClientId { get; set; }
    public string? TwitchBotUserId { get; set; }
    public string? TwitchBotAccessToken { get; set; }
    public string? TwitchBotRefreshToken { get; set; }
    public string? YouTubeChannelId { get; set; }
    public string? YouTubeChannelTitle { get; set; }
    public string? YouTubeStreamerAccessToken { get; set; }
    public string? YouTubeStreamerRefreshToken { get; set; }
    public string? YouTubeBotChannelId { get; set; }
    public string? YouTubeBotAccessToken { get; set; }
    public string? YouTubeBotRefreshToken { get; set; }
    /// <summary>Altstream channel (username) whose public chat feed is read.</summary>
    public string? AltstreamChannel { get; set; }
    /// <summary>Channel bot token (as_bot_...), needed to send chat for cross-posting.</summary>
    public string? AltstreamBotToken { get; set; }
    /// <summary>Optional stream key; the only credential /api/activity accepts, which is the only source of follows.</summary>
    public string? AltstreamStreamKey { get; set; }
    public bool CrossPostChatEnabled { get; set; }
    public string? CrossPostToTwitchTemplate { get; set; }
    public string? CrossPostToYouTubeTemplate { get; set; }
    public string? CrossPostToAltstreamTemplate { get; set; }
    public string? BlueSkyIdentifier { get; set; }
    public string? BlueSkyAppPassword { get; set; }
    public bool BlueSkyPostOnStreamStart { get; set; } = true;
    public bool BlueSkyPostOnStreamStop { get; set; } = true;
    public string? BlueSkyStreamStartedTemplate { get; set; }
    public string? BlueSkyStreamStoppedTemplate { get; set; }
    public string DisplayName { get; set; } = string.Empty;
    public string OverlayToken { get; set; } = string.Empty;
    public string FollowerOverlayToken { get; set; } = string.Empty;
    public string SubscriberOverlayToken { get; set; } = string.Empty;
    public string? CustomOverlayToken { get; set; }
    public string? CustomOverlayName { get; set; }
    public string? CustomOverlayHtml { get; set; }
    public string? CustomOverlayCss { get; set; }
    public string? CustomOverlayJs { get; set; }
    public string? CustomOverlayFieldsJson { get; set; }
    public string? CustomOverlayDataJson { get; set; }
    public DateTime? CustomOverlayUpdatedUtc { get; set; }
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

    public ICollection<LiveNotificationEvent> LiveNotificationEvents { get; set; } = new List<LiveNotificationEvent>();
    public ICollection<SubscriberNotificationEvent> SubscriberNotificationEvents { get; set; } = new List<SubscriberNotificationEvent>();
    public ICollection<TimedChatMessage> TimedChatMessages { get; set; } = new List<TimedChatMessage>();
    public ICollection<ViewerDurationSample> ViewerDurationSamples { get; set; } = new List<ViewerDurationSample>();
    public OverlaySnapshot? OverlaySnapshot { get; set; }
    public YouTubeLiveState? YouTubeLiveState { get; set; }
}