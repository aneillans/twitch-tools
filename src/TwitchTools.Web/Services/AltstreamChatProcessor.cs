using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using TwitchTools.Web.Data;
using TwitchTools.Web.Domain;
using TwitchTools.Web.Services.Clients;

namespace TwitchTools.Web.Services;

public interface IAltstreamChatProcessor
{
    Task ProcessAsync(Guid streamerId, AltstreamStreamItem item, CancellationToken cancellationToken);

    Task ProcessFollowAsync(Guid streamerId, AltstreamActivityEvent follow, CancellationToken cancellationToken);
}

/// <summary>
/// Routes Altstream chat and events the same way Twitch and YouTube chat are routed: the portal chat
/// window, the custom overlay widget (messages only) and cross-posting.
/// </summary>
public sealed class AltstreamChatProcessor(
    AppDbContext dbContext,
    IOverlayEventBroker overlayEventBroker,
    [FromKeyedServices(StreamerChatFeed.BrokerKey)] IOverlayEventBroker streamerChatBroker,
    ICrossPostChatService crossPostChatService,
    AltstreamSentMessageTracker sentMessages,
    ILogger<AltstreamChatProcessor> logger) : IAltstreamChatProcessor
{
    public async Task ProcessAsync(Guid streamerId, AltstreamStreamItem item, CancellationToken cancellationToken)
    {
        var streamer = await dbContext.Streamers.AsNoTracking().FirstOrDefaultAsync(x => x.Id == streamerId, cancellationToken);
        if (streamer?.AltstreamChannel is null)
        {
            return;
        }

        if (item.Kind == AltstreamStreamItemKind.Event)
        {
            await PublishEventAsync(streamer.Id, item.EventType ?? "event", item.DisplayName, item.Summary ?? string.Empty, item.Text, item.SentUtc, cancellationToken);
            return;
        }

        // The echo of a line this app cross-posted to Altstream: already shown when it arrived on the
        // other platform, and forwarding it again would loop.
        if (item.IsBot && sentMessages.TryConsume(streamer.AltstreamChannel, item.Text))
        {
            return;
        }

        await streamerChatBroker.PublishAsync(
            StreamerChatFeed.Key(streamer.Id),
            JsonSerializer.Serialize(
                new StreamerChatMessage(ChatPlatforms.Altstream, item.MessageId, item.UserId, item.UserLogin, item.DisplayName, item.Text, [], item.SentUtc),
                JsonSerializerOptions.Web),
            cancellationToken);

        if (!string.IsNullOrWhiteSpace(streamer.CustomOverlayToken))
        {
            await overlayEventBroker.PublishAsync(streamer.CustomOverlayToken, JsonSerializer.Serialize(BuildOverlayPayload(item)), cancellationToken);
        }

        // Shared-chat messages belong to the partner channel's chat; bots are not people chatting.
        var fromSharedChat = item.SourceChannel is not null
            && !string.Equals(item.SourceChannel, streamer.AltstreamChannel, StringComparison.OrdinalIgnoreCase);
        if (!item.IsBot && !fromSharedChat)
        {
            await crossPostChatService.CrossPostAsync(streamer, ChatPlatforms.Altstream, item.DisplayName, item.Text, cancellationToken);
        }
    }

    public async Task ProcessFollowAsync(Guid streamerId, AltstreamActivityEvent follow, CancellationToken cancellationToken)
    {
        var streamer = await dbContext.Streamers
            .Include(x => x.OverlaySnapshot)
            .FirstOrDefaultAsync(x => x.Id == streamerId, cancellationToken);
        if (streamer is null)
        {
            return;
        }

        var name = follow.UserName ?? follow.UserLogin ?? "Someone";
        var followedUtc = (follow.Timestamp ?? DateTimeOffset.UtcNow).UtcDateTime;

        // The follower overlay shows the most recent follow from any platform.
        var snapshot = streamer.OverlaySnapshot;
        if (snapshot is null)
        {
            snapshot = new OverlaySnapshot { StreamerId = streamer.Id };
            dbContext.OverlaySnapshots.Add(snapshot);
        }

        if (snapshot.LastFollowerUtc is null || followedUtc >= snapshot.LastFollowerUtc)
        {
            snapshot.LastFollowerName = name;
            snapshot.LastFollowerUtc = followedUtc;
            snapshot.UpdatedUtc = DateTime.UtcNow;
            await dbContext.SaveChangesAsync(cancellationToken);
        }

        logger.LogInformation("Recorded Altstream follower for {Streamer}. User={UserName}", streamer.DisplayName, name);
        await PublishEventAsync(streamer.Id, "follow", name, "followed", null, follow.Timestamp ?? DateTimeOffset.UtcNow, cancellationToken);
    }

    private Task PublishEventAsync(Guid streamerId, string eventType, string displayName, string summary, string? message, DateTimeOffset sentUtc, CancellationToken cancellationToken) =>
        streamerChatBroker.PublishAsync(
            StreamerChatFeed.Key(streamerId),
            JsonSerializer.Serialize(
                new StreamerChatEvent(ChatPlatforms.Altstream, eventType, displayName, summary, string.IsNullOrWhiteSpace(message) ? null : message, sentUtc),
                JsonSerializerOptions.Web),
            cancellationToken);

    // Same StreamElements-style shape the Twitch and YouTube paths publish.
    private static object BuildOverlayPayload(AltstreamStreamItem item) => new
    {
        listener = "message",
        platform = ChatPlatforms.Altstream,
        @event = new
        {
            data = new
            {
                text = item.Text,
                displayName = item.DisplayName,
                nick = item.UserLogin ?? item.DisplayName,
                userId = item.UserId,
                msgId = item.MessageId,
                badges = Array.Empty<object>(),
                tags = new
                {
                    badges = string.Empty,
                    subscriber = item.IsSubscriber ? "1" : "0",
                    mod = item.IsModerator ? "1" : "0",
                    color = string.IsNullOrWhiteSpace(item.Color) ? "#FFFFFF" : item.Color
                }
            },
            renderedText = WebUtility.HtmlEncode(item.Text)
        }
    };
}
