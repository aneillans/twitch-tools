using System.Collections.Concurrent;

namespace TwitchTools.Web.Services;

/// <summary>
/// Remembers chat lines this app just sent to Altstream, so the copy that comes back on the chat
/// stream can be dropped. Altstream bot messages carry no bot name, so they cannot be told apart
/// from other bots' messages by author; matching on channel and text can. Recorded before sending,
/// because the stream can deliver the echo before the send call returns.
/// </summary>
public sealed class AltstreamSentMessageTracker(TimeProvider timeProvider)
{
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(2);
    private readonly ConcurrentDictionary<string, DateTimeOffset> _sent = new(StringComparer.Ordinal);

    public AltstreamSentMessageTracker()
        : this(TimeProvider.System)
    {
    }

    public void Record(string channel, string text)
    {
        var now = timeProvider.GetUtcNow();
        foreach (var (key, sentAt) in _sent)
        {
            if (now - sentAt > Window)
            {
                _sent.TryRemove(key, out _);
            }
        }

        _sent[Key(channel, text)] = now;
    }

    /// <summary>True (and forgets it) when this line was sent by the app within the window.</summary>
    public bool TryConsume(string channel, string text) =>
        _sent.TryRemove(Key(channel, text), out var sentAt) && timeProvider.GetUtcNow() - sentAt <= Window;

    private static string Key(string channel, string text) => channel.ToUpperInvariant() + "\n" + text.Trim();
}
