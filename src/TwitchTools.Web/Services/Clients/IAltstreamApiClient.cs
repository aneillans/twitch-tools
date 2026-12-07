namespace TwitchTools.Web.Services.Clients;

/// <summary>
/// Altstream (altstream.online) API. Chat is read from the public v2 SSE stream; sending uses a
/// channel bot token; follows only come from /api/activity, which requires the stream key.
/// Altstream has no moderation (delete/timeout/ban) API.
/// </summary>
public interface IAltstreamApiClient
{
    /// <summary>Looks up which channel a bot token belongs to. Null when the token is unknown or revoked.</summary>
    Task<AltstreamBotTokenInfo?> LookupBotTokenAsync(string botToken, CancellationToken cancellationToken);

    Task<bool> SendChatMessageAsync(string channel, string message, string botToken, CancellationToken cancellationToken);

    /// <summary>Recent channel activity (follows, subs, tips, raids). Fails when the stream key is wrong.</summary>
    Task<AltstreamActivityResult> GetActivityAsync(string channel, string streamKey, CancellationToken cancellationToken);

    /// <summary>
    /// Opens the chat/event SSE stream. The caller owns the returned response and reads its body
    /// until it ends or is cancelled. The bot token is optional; it lets gated (18+) channels be read.
    /// </summary>
    Task<HttpResponseMessage> OpenChatStreamAsync(string channel, string? botToken, CancellationToken cancellationToken);
}

public sealed record AltstreamBotTokenInfo(string Channel, string? BotName);

public sealed record AltstreamActivityEvent(string Id, string Type, string? UserName, string? UserLogin, DateTimeOffset? Timestamp, string? Details);

public sealed record AltstreamActivityResult(bool IsSuccess, IReadOnlyList<AltstreamActivityEvent> Events, string? ErrorMessage);
