using System.Globalization;
using System.Text.Json;

namespace TwitchTools.Web.Services;

/// <summary>
/// Turns one Altstream chat-stream payload into a chat message or a channel event. Altstream only
/// documents the message shape fully (v2: author / message objects); event payloads are read
/// leniently from both the v2 shape and the v1 flat-plus-"data" shape so a field moving between
/// the two does not drop the event.
/// </summary>
public static class AltstreamEventParser
{
    public static IReadOnlyList<AltstreamStreamItem> Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.ValueKind == JsonValueKind.Array)
        {
            return root.EnumerateArray()
                .Where(x => x.ValueKind == JsonValueKind.Object)
                .Select(ParseItem)
                .OfType<AltstreamStreamItem>()
                .ToArray();
        }

        return root.ValueKind == JsonValueKind.Object && ParseItem(root) is { } item ? [item] : [];
    }

    private static AltstreamStreamItem? ParseItem(JsonElement root)
    {
        var type = Str(root, "type") ?? Str(root, "event") ?? "message";
        var author = Obj(root, "author");
        var data = Obj(root, "data");
        var message = Obj(root, "message");

        var authorName = (author is { } a ? Str(a, "displayName") ?? Str(a, "channelName") : null)
            ?? Str(root, "author")
            ?? Str(root, "authorUsername");
        var authorLogin = (author is { } a2 ? Str(a2, "channelName") : null) ?? Str(root, "authorUsername");
        var authorId = (author is { } a3 ? Str(a3, "id") : null) ?? authorLogin ?? string.Empty;
        var text = (message is { } m ? Str(m, "text") : null) ?? Str(root, "text") ?? (data is { } d ? Str(d, "text") : null);
        var sentUtc = Long(root, "sentAt") is { } ms ? DateTimeOffset.FromUnixTimeMilliseconds(ms) : DateTimeOffset.UtcNow;

        switch (type)
        {
            case "message":
            case "reply":
            {
                var sticker = message is { } m2 && Obj(m2, "sticker") is { } s ? Str(s, "name") : Str(root, "stickerName");
                if (string.IsNullOrWhiteSpace(text))
                {
                    if (string.IsNullOrWhiteSpace(sticker))
                    {
                        return null;
                    }

                    text = $"[{sticker}]";
                }

                var roles = author is { } a4 ? Obj(a4, "roles") : Obj(root, "roles");
                return new AltstreamStreamItem(
                    AltstreamStreamItemKind.Message,
                    (message is { } m3 ? Str(m3, "id") : null) ?? Str(root, "id") ?? string.Empty,
                    authorId,
                    authorLogin,
                    string.IsNullOrWhiteSpace(authorName) ? "Altstream viewer" : authorName,
                    text,
                    sentUtc,
                    IsBot: Str(root, "source") == "bot" || (author is { } a5 && Bool(a5, "isBot")),
                    IsSubscriber: roles is { } r && (Bool(r, "channelSubscriber") || Bool(r, "subscriber")),
                    IsModerator: roles is { } r2 && (Bool(r2, "moderator") || Bool(r2, "broadcaster")),
                    Color: (author is { } a6 ? Str(a6, "color") : null) ?? Str(root, "userColor"),
                    SourceChannel: Str(root, "sourceChannel"));
            }

            case "tip":
            {
                var name = Any(data, root, "from", "supporterName", "fromName", "username") ?? authorName ?? "Someone";
                var amount = Any(data, root, "amount");
                var currency = Any(data, root, "currency");
                var shown = amount is null ? null : FormatAmount(amount, currency);
                var note = Any(data, root, "message") ?? text;
                return Event("tip", name, shown is null ? "sent a tip" : $"tipped {shown}", note, sentUtc);
            }

            case "subscription":
            {
                var name = Any(data, root, "from", "supporterName", "username") ?? authorName ?? "Someone";
                var tier = Any(data, root, "tier");
                return Event("subscribe", name, string.IsNullOrWhiteSpace(tier) ? "became a supporter" : $"became a supporter ({tier})", Any(data, root, "message"), sentUtc);
            }

            case "shop":
            {
                var name = Any(data, root, "from", "supporterName", "username") ?? authorName ?? "Someone";
                return Event("shop", name, "bought from the shop", Any(data, root, "message") ?? text, sentUtc);
            }

            case "redemption":
            case "highlight":
            {
                var name = Any(data, root, "from", "username") ?? authorName ?? "Someone";
                var reward = Any(data, root, "rewardName") ?? (type == "highlight" ? "Highlight Message" : "a reward");
                var cost = Any(data, root, "cost");
                var pointsName = Any(data, root, "pointsName") ?? "points";
                var summary = cost is null ? $"redeemed {reward}" : $"redeemed {reward} ({cost} {pointsName})";
                return Event("redemption", name, summary, Any(data, root, "userInput") ?? text, sentUtc);
            }

            case "raid":
            case "raid_received":
            {
                var raider = Obj(root, "raider") ?? (data is { } d2 ? Obj(d2, "raider") : null);
                var name = (raider is { } rd ? Str(rd, "displayName") ?? Str(rd, "channelName") ?? Str(rd, "username") : null)
                    ?? Any(data, root, "raider", "from")
                    ?? authorName
                    ?? "Someone";
                var viewers = Any(data, root, "viewerCount", "viewers");
                return Event("raid", name, viewers is null ? "raided" : $"raided with {viewers} viewer{(viewers == "1" ? string.Empty : "s")}", null, sentUtc);
            }

            default:
                // delete, clear and anything new: not shown.
                return null;
        }
    }

    private static AltstreamStreamItem Event(string eventType, string name, string summary, string? note, DateTimeOffset sentUtc) =>
        new(AltstreamStreamItemKind.Event, string.Empty, string.Empty, null, name, string.IsNullOrWhiteSpace(note) ? string.Empty : note, sentUtc, EventType: eventType, Summary: summary);

    private static string FormatAmount(string amount, string? currency)
    {
        if (string.IsNullOrWhiteSpace(currency))
        {
            return amount;
        }

        return decimal.TryParse(amount, NumberStyles.Number, CultureInfo.InvariantCulture, out var value)
            ? $"{value:0.00} {currency.ToUpperInvariant()}"
            : $"{amount} {currency.ToUpperInvariant()}";
    }

    /// <summary>First non-empty value among the names, looked up in data first, then the root.</summary>
    private static string? Any(JsonElement? data, JsonElement root, params string[] names)
    {
        foreach (var name in names)
        {
            if (data is { } d && Str(d, name) is { } fromData)
            {
                return fromData;
            }

            if (Str(root, name) is { } fromRoot)
            {
                return fromRoot;
            }
        }

        return null;
    }

    private static JsonElement? Obj(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Object ? value : null;

    /// <summary>String or number as text; null for anything else or blank.</summary>
    private static string? Str(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value))
        {
            return null;
        }

        var text = value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number => value.GetRawText(),
            _ => null
        };
        return string.IsNullOrWhiteSpace(text) ? null : text;
    }

    private static long? Long(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number) ? number : null;

    private static bool Bool(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;
}

public enum AltstreamStreamItemKind
{
    Message,
    Event
}

public sealed record AltstreamStreamItem(
    AltstreamStreamItemKind Kind,
    string MessageId,
    string UserId,
    string? UserLogin,
    string DisplayName,
    string Text,
    DateTimeOffset SentUtc,
    bool IsBot = false,
    bool IsSubscriber = false,
    bool IsModerator = false,
    string? Color = null,
    string? SourceChannel = null,
    string? EventType = null,
    string? Summary = null);
