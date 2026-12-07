using TwitchTools.Web.Domain;

namespace TwitchTools.Web.Services;

/// <summary>
/// Mirrors a chat message that arrived on one platform onto every other platform the streamer has a
/// bot connected for (Twitch, YouTube, Altstream). Callers must first drop messages authored by the
/// streamer's own bot identity on the source platform, so mirrored messages are never mirrored again.
/// </summary>
public interface ICrossPostChatService
{
    /// <summary>Posts the message to every platform other than the source (one of <see cref="ChatPlatforms"/>).</summary>
    Task CrossPostAsync(Streamer streamer, string sourcePlatform, string authorDisplayName, string messageText, CancellationToken cancellationToken);
}
