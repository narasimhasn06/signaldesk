using SignalDesk.Core.Content;

namespace SignalDesk.Tests;

/// <summary>Day 9: what a Short is sent to YouTube with, and the daily upload guard.</summary>
public class YouTubeRulesTests
{
    private static readonly DateTime Now = new(2026, 12, 23, 10, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Metadata_adds_Shorts_keeps_YouTube_limits_and_always_discloses_AI()
    {
        var m = YouTubeRules.Build("Claude <5.6> is out", "What changed.\n\nSources:\n- Simon Willison: https://simonwillison.net/x",
            ["AI", "Claude", "#Anthropic", "claude"], "en", "public", null);
        Assert.Equal("Claude 5.6 is out", m.Title);                      // < and > are refused by YouTube
        Assert.EndsWith("\n\n#Shorts", m.Description);
        Assert.Contains("Sources:\n- Simon Willison", m.Description);    // the source links stay
        Assert.Equal(new[] { "AI", "Claude", "Anthropic" }, m.Tags);      // no #, no duplicates
        Assert.Equal(("28", "en", "public"), (m.CategoryId, m.Language, m.Privacy));
        Assert.True(m.ContainsSyntheticMedia);

        // #Shorts already there: not added twice.
        Assert.Equal(1, CountShorts(YouTubeRules.Build("T", "Watch this #shorts", [], "en", "private", null).Description));

        var longTitle = YouTubeRules.Build(string.Join(' ', Enumerable.Repeat("word", 40)), "", [], null, "private", null);
        Assert.True(longTitle.Title.Length <= YouTubeRules.TitleMax);
        Assert.EndsWith("…", longTitle.Title);
        Assert.Null(longTitle.Language);

        var longText = YouTubeRules.Build("T", new string('é', 4000), [], "en", "private", null);  // 2 bytes each
        Assert.True(System.Text.Encoding.UTF8.GetByteCount(longText.Description) <= YouTubeRules.DescriptionMaxBytes);
        Assert.EndsWith("…\n\n#Shorts", longText.Description);             // cut before the tag, so #Shorts survives
    }

    private static int CountShorts(string s) => s.Split("#shorts", StringSplitOptions.None).Length - 1
        + s.Split("#Shorts", StringSplitOptions.None).Length - 1;

    [Fact]
    public void Tags_stop_before_500_characters_counting_commas_and_quotes()
    {
        var tags = Enumerable.Range(0, 60).Select(i => $"tag number {i:00}").ToList();  // 13 chars + 2 quotes each
        var kept = YouTubeRules.FitTags(tags);
        var used = kept.Sum(YouTubeRules.TagCost) + kept.Count - 1;
        Assert.True(used <= YouTubeRules.TagsMaxCharacters);
        Assert.True(used + 1 + YouTubeRules.TagCost(tags[kept.Count]) > YouTubeRules.TagsMaxCharacters);
        Assert.Equal(tags.Take(kept.Count), kept);
        Assert.Equal(new[] { "a b" }, YouTubeRules.FitTags(["a,b", " ", "<a b>"]));
    }

    [Fact]
    public void A_scheduled_upload_is_private_until_its_time_and_needs_some_lead()
    {
        var at = Now.AddHours(2);
        var m = YouTubeRules.Build("T", "D", [], "en", "public", at);
        Assert.Equal(("private", at), (m.Privacy, m.PublishAt));
        Assert.Empty(YouTubeRules.Problems(m, 58.5, Now));

        var soon = YouTubeRules.Build("T", "D", [], "en", "private", Now.AddMinutes(5));
        Assert.Contains(YouTubeRules.Problems(soon, 58.5, Now), p => p.Contains("15 minutes"));
        Assert.Equal("private", YouTubeRules.Build("T", "D", [], "en", "everyone", null).Privacy);
    }

    [Fact]
    public void Shorts_are_at_most_three_minutes_and_need_a_title()
    {
        var ok = YouTubeRules.Build("T", "D", [], "en", "private", null);
        Assert.Empty(YouTubeRules.Problems(ok, 180, Now));
        Assert.Contains(YouTubeRules.Problems(ok, 181, Now), p => p.Contains("180 seconds"));
        Assert.Contains(YouTubeRules.Problems(YouTubeRules.Build(" <> ", "D", [], "en", "private", null), 60, Now), p => p.Contains("title is empty"));
    }

    [Fact]
    public void The_quota_guard_counts_down_and_never_goes_below_zero()
    {
        Assert.Equal(3, YouTubeRules.Remaining(0, 3));
        Assert.Equal(1, YouTubeRules.Remaining(2, 3));
        Assert.Equal(0, YouTubeRules.Remaining(3, 3));
        Assert.Equal(0, YouTubeRules.Remaining(5, 3));
        Assert.Equal("https://youtube.com/shorts/abc", YouTubeRules.ShortUrl("abc"));
    }

    [Theory]
    [InlineData("https://youtube.com/shorts/Abc-def_123?feature=share", "Abc-def_123")]
    [InlineData("https://www.youtube.com/watch?v=Abc-def_123&t=4", "Abc-def_123")]
    [InlineData("youtu.be/Abc-def_123", "Abc-def_123")]
    [InlineData("https://studio.youtube.com/video/Abc-def_123/edit", "Abc-def_123")]
    [InlineData("https://m.youtube.com/watch?feature=x&v=Abc-def_123", "Abc-def_123")]
    [InlineData("https://example.com/watch?v=Abc-def_123", null)]
    [InlineData("https://youtube.com/shorts/short", null)]
    [InlineData("", null)]
    public void A_pasted_link_gives_the_video_id(string link, string? id) => Assert.Equal(id, YouTubeRules.VideoId(link));
}
