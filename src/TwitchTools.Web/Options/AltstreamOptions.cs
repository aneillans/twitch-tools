namespace TwitchTools.Web.Options;

public sealed class AltstreamOptions
{
    public const string SectionName = "Altstream";

    public string BaseUrl { get; set; } = "https://altstream.online";

    /// <summary>How often the set of connected streamers is re-read to open, restart or close chat streams.</summary>
    public int ReconcileIntervalSeconds { get; set; } = 30;

    /// <summary>How often /api/activity is polled for follows (only for streamers with a stream key).</summary>
    public int ActivityPollIntervalSeconds { get; set; } = 30;
}
