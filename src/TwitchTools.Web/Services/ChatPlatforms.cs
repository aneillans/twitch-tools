namespace TwitchTools.Web.Services;

/// <summary>Platform ids used in chat payloads and cross-posting.</summary>
public static class ChatPlatforms
{
    public const string Twitch = "twitch";
    public const string YouTube = "youtube";
    public const string Altstream = "altstream";

    public static string DisplayName(string platform) => platform switch
    {
        Twitch => "Twitch",
        YouTube => "YouTube",
        Altstream => "Altstream",
        _ => platform
    };
}
