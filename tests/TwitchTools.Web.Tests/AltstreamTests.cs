using FluentAssertions;
using TwitchTools.Web.Services;

namespace TwitchTools.Web.Tests;

public sealed class AltstreamTests
{
    [Fact]
    public void Parses_a_v2_chat_message()
    {
        const string json = """
            {"id":"10492819","type":"message","source":"local","sentAt":1793740948000,
             "author":{"id":"u_9921","displayName":"ViewerOne","channelName":"viewerone","color":"#38bdf8",
               "roles":{"broadcaster":false,"moderator":true,"channelSubscriber":true},"badges":["channelSubscriber"]},
             "message":{"id":"10492819","text":"Great stream today!"}}
            """;

        var item = AltstreamEventParser.Parse(json).Should().ContainSingle().Subject;

        item.Kind.Should().Be(AltstreamStreamItemKind.Message);
        item.MessageId.Should().Be("10492819");
        item.UserId.Should().Be("u_9921");
        item.UserLogin.Should().Be("viewerone");
        item.DisplayName.Should().Be("ViewerOne");
        item.Text.Should().Be("Great stream today!");
        item.IsSubscriber.Should().BeTrue();
        item.IsModerator.Should().BeTrue();
        item.IsBot.Should().BeFalse();
        item.SentUtc.Should().Be(DateTimeOffset.FromUnixTimeMilliseconds(1793740948000));
    }

    [Fact]
    public void Marks_bot_messages()
    {
        const string json = """{"type":"message","source":"bot","author":{"displayName":"chan","isBot":true},"message":{"id":"1","text":"hi"}}""";

        AltstreamEventParser.Parse(json).Should().ContainSingle().Which.IsBot.Should().BeTrue();
    }

    [Fact]
    public void Shows_a_sticker_only_message_by_name()
    {
        const string json = """{"type":"message","author":{"displayName":"A"},"message":{"id":"1","sticker":{"name":"hype","url":"x"}}}""";

        AltstreamEventParser.Parse(json).Should().ContainSingle().Which.Text.Should().Be("[hype]");
    }

    [Fact]
    public void Parses_a_tip_from_the_data_object()
    {
        const string json = """{"type":"tip","data":{"from":"Supporter","amount":"5","currency":"usd","message":"keep it up"}}""";

        var item = AltstreamEventParser.Parse(json).Should().ContainSingle().Subject;

        item.Kind.Should().Be(AltstreamStreamItemKind.Event);
        item.EventType.Should().Be("tip");
        item.DisplayName.Should().Be("Supporter");
        item.Summary.Should().Be("tipped 5.00 USD");
        item.Text.Should().Be("keep it up");
    }

    [Fact]
    public void Parses_a_v2_raid_with_a_raider_profile()
    {
        const string json = """{"type":"raid_received","raider":{"displayName":"Greb","channelName":"greb"},"viewerCount":15}""";

        var item = AltstreamEventParser.Parse(json).Should().ContainSingle().Subject;

        item.EventType.Should().Be("raid");
        item.DisplayName.Should().Be("Greb");
        item.Summary.Should().Be("raided with 15 viewers");
    }

    [Fact]
    public void Parses_a_redemption()
    {
        const string json = """{"type":"redemption","data":{"from":"Viewer","rewardName":"Hydrate","cost":250,"pointsName":"Points","userInput":"now!"}}""";

        var item = AltstreamEventParser.Parse(json).Should().ContainSingle().Subject;

        item.Summary.Should().Be("redeemed Hydrate (250 Points)");
        item.Text.Should().Be("now!");
    }

    [Theory]
    [InlineData("""{"type":"delete","targetId":"1"}""")]
    [InlineData("""{"type":"clear"}""")]
    [InlineData("""{"type":"message","author":{"displayName":"A"},"message":{"id":"1","text":"  "}}""")]
    public void Ignores_moderation_and_empty_payloads(string json) =>
        AltstreamEventParser.Parse(json).Should().BeEmpty();

    [Fact]
    public void Parses_each_item_of_an_array_payload()
    {
        const string json = """[{"type":"message","author":"a","text":"one"},{"type":"clear"},{"type":"message","author":"b","text":"two"}]""";

        AltstreamEventParser.Parse(json).Select(x => x.Text).Should().Equal("one", "two");
    }

    [Fact]
    public async Task Reads_multi_line_data_and_skips_comments()
    {
        using var reader = new StringReader(": keep-alive\n\ndata: {\"a\":1}\n\nevent: x\ndata: line1\ndata: line2\n\ndata: tail");
        var events = new List<string>();

        await foreach (var data in ServerSentEventReader.ReadAsync(reader, TimeSpan.FromSeconds(5), CancellationToken.None))
        {
            events.Add(data);
        }

        events.Should().Equal("{\"a\":1}", "line1\nline2", "tail");
    }

    [Fact]
    public void Tracker_matches_a_sent_line_once()
    {
        var tracker = new AltstreamSentMessageTracker();
        tracker.Record("MyChannel", "[Twitch] bob: hi");

        tracker.TryConsume("mychannel", "[Twitch] bob: hi").Should().BeTrue();
        tracker.TryConsume("mychannel", "[Twitch] bob: hi").Should().BeFalse();
        tracker.TryConsume("mychannel", "something else").Should().BeFalse();
    }
}
