using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TwitchTools.Web.Data;
using TwitchTools.Web.Domain;
using TwitchTools.Web.Options;
using TwitchTools.Web.Services.Clients;

namespace TwitchTools.Web.Services;

public sealed class CrossPostChatService(
    AppDbContext dbContext,
    ITwitchApiClient twitchApiClient,
    IYouTubeApiClient youTubeApiClient,
    IAltstreamApiClient altstreamApiClient,
    AltstreamSentMessageTracker altstreamSentMessages,
    IOptions<TwitchOptions> twitchOptions,
    IOptions<FeatureFlagsOptions> featureFlags,
    ILogger<CrossPostChatService> logger) : ICrossPostChatService
{
    public const string DefaultCrossPostTemplate = "[{platform}] {user}: {message}";

    public static bool HasTwitchBot(Streamer streamer) =>
        !string.IsNullOrWhiteSpace(streamer.TwitchBotUserId) && !string.IsNullOrWhiteSpace(streamer.TwitchBotAccessToken);

    public static bool HasYouTubeBot(Streamer streamer) =>
        !string.IsNullOrWhiteSpace(streamer.YouTubeBotChannelId) && !string.IsNullOrWhiteSpace(streamer.YouTubeBotAccessToken);

    public static bool HasAltstreamBot(Streamer streamer) =>
        !string.IsNullOrWhiteSpace(streamer.AltstreamChannel) && !string.IsNullOrWhiteSpace(streamer.AltstreamBotToken);

    /// <summary>Cross-posting needs a bot on at least two platforms.</summary>
    public static bool IsConfigured(Streamer streamer) =>
        new[] { HasTwitchBot(streamer), HasYouTubeBot(streamer), HasAltstreamBot(streamer) }.Count(x => x) >= 2;

    public async Task CrossPostAsync(Streamer streamer, string sourcePlatform, string authorDisplayName, string messageText, CancellationToken cancellationToken)
    {
        if (featureFlags.Value.DisableExternalPosting || !streamer.CrossPostChatEnabled)
        {
            return;
        }

        var source = ChatPlatforms.DisplayName(sourcePlatform);

        if (sourcePlatform != ChatPlatforms.Twitch)
        {
            await TryPostAsync(ChatPlatforms.Twitch, streamer, () => PostToTwitchAsync(streamer, source, authorDisplayName, messageText, cancellationToken));
        }

        if (sourcePlatform != ChatPlatforms.YouTube)
        {
            await TryPostAsync(ChatPlatforms.YouTube, streamer, () => PostToYouTubeAsync(streamer, source, authorDisplayName, messageText, cancellationToken));
        }

        if (sourcePlatform != ChatPlatforms.Altstream)
        {
            await TryPostAsync(ChatPlatforms.Altstream, streamer, () => PostToAltstreamAsync(streamer, source, authorDisplayName, messageText, cancellationToken));
        }
    }

    // One destination failing must not stop the others.
    private async Task TryPostAsync(string destination, Streamer streamer, Func<Task> post)
    {
        try
        {
            await post();
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            logger.LogWarning(ex, "Cross-post to {Destination} failed for {Streamer}.", destination, streamer.DisplayName);
        }
    }

    private async Task PostToTwitchAsync(Streamer streamer, string source, string author, string text, CancellationToken cancellationToken)
    {
        var auth = BuildTwitchBotAuth(streamer, twitchOptions.Value);
        if (auth is null)
        {
            return;
        }

        var formatted = FormatMessage(streamer.CrossPostToTwitchTemplate, source, author, text);
        await twitchApiClient.SendChatMessageAsync(streamer.TwitchUserId, formatted, auth, cancellationToken);
        logger.LogDebug("Cross-posted {Source} chat message to Twitch for {Streamer}.", source, streamer.DisplayName);
    }

    private async Task PostToYouTubeAsync(Streamer streamer, string source, string author, string text, CancellationToken cancellationToken)
    {
        if (!HasYouTubeBot(streamer))
        {
            return;
        }

        var liveChatId = await dbContext.YouTubeLiveStates
            .AsNoTracking()
            .Where(x => x.StreamerId == streamer.Id && x.IsLive)
            .Select(x => x.LiveChatId)
            .FirstOrDefaultAsync(cancellationToken);

        if (string.IsNullOrWhiteSpace(liveChatId))
        {
            logger.LogDebug("Skipping {Source}->YouTube cross-post for {Streamer} because YouTube is not currently live.", source, streamer.DisplayName);
            return;
        }

        var formatted = FormatMessage(streamer.CrossPostToYouTubeTemplate, source, author, text);
        if (await youTubeApiClient.SendLiveChatMessageAsync(liveChatId, formatted, new YouTubeAuthContext(streamer.YouTubeBotAccessToken!), cancellationToken))
        {
            logger.LogDebug("Cross-posted {Source} chat message to YouTube for {Streamer}.", source, streamer.DisplayName);
        }
    }

    private async Task PostToAltstreamAsync(Streamer streamer, string source, string author, string text, CancellationToken cancellationToken)
    {
        if (!HasAltstreamBot(streamer))
        {
            return;
        }

        var formatted = FormatMessage(streamer.CrossPostToAltstreamTemplate, source, author, text);
        altstreamSentMessages.Record(streamer.AltstreamChannel!, formatted);
        if (await altstreamApiClient.SendChatMessageAsync(streamer.AltstreamChannel!, formatted, streamer.AltstreamBotToken!, cancellationToken))
        {
            logger.LogDebug("Cross-posted {Source} chat message to Altstream for {Streamer}.", source, streamer.DisplayName);
        }
    }

    private static string FormatMessage(string? template, string platform, string user, string message)
    {
        var effective = string.IsNullOrWhiteSpace(template) ? DefaultCrossPostTemplate : template;
        return effective
            .Replace("{platform}", platform, StringComparison.Ordinal)
            .Replace("{user}", user, StringComparison.Ordinal)
            .Replace("{message}", message, StringComparison.Ordinal);
    }

    private static TwitchAuthContext? BuildTwitchBotAuth(Streamer streamer, TwitchOptions options)
    {
        if (!HasTwitchBot(streamer))
        {
            return null;
        }

        var clientId = string.IsNullOrWhiteSpace(streamer.TwitchClientId) ? options.DefaultClientId : streamer.TwitchClientId;
        if (string.IsNullOrWhiteSpace(clientId) || string.IsNullOrWhiteSpace(streamer.TwitchUserId))
        {
            return null;
        }

        return new TwitchAuthContext(clientId, streamer.TwitchBotAccessToken!, streamer.TwitchBotUserId, streamer.TwitchBotUserId);
    }
}
