using SignalDesk.Core.Domain;
using SignalDesk.Core.Echo;
using SignalDesk.Core.Metrics;
using SignalDesk.Infrastructure.Metrics;

namespace SignalDesk.Tests;

/// <summary>Day 12: learning stays careful, and the counts say what people could really see.</summary>
public class MetricsRulesTests
{
    private static readonly int[] Own = [20, 25, 20, 20, 15];

    private static MeasuredStory Story(double depth, long views, double recency = 0.5, string channel = "YouTube") =>
        new([recency, 0.5, depth, 0.5, 1], new Dictionary<string, long> { [channel] = views });

    private static List<MeasuredStory> DeepOnesWin(int n) => [.. Enumerable.Range(0, n).Select(i => Story(i / (double)n, 100 + 50 * i, recency: 1 - i / (double)n))];

    [Fact]
    public void Too_few_stories_change_nothing()
    {
        var a = WeightLearning.Advise(DeepOnesWin(7), Own, Own);
        Assert.Equal(Own, a.Weights);
        Assert.Contains("7 of the 8", a.Reason);
    }

    [Fact]
    public void A_clear_link_moves_two_points_and_keeps_the_sum()
    {
        var a = WeightLearning.Advise(DeepOnesWin(10), Own, Own);
        Assert.Equal([18, 25, 22, 20, 15], a.Weights);
        Assert.StartsWith("Depth +2, Recency -2", a.Reason);
    }

    [Fact]
    public void It_never_moves_more_than_ten_points_from_the_owners_weights()
    {
        IReadOnlyList<int> now = Own;
        for (var week = 0; week < 30; week++) now = WeightLearning.Advise(DeepOnesWin(12), now, Own).Weights;
        Assert.Equal(100, now.Sum());
        Assert.Equal(30, now[2]);
        Assert.All(now.Zip(Own), x => Assert.InRange(x.First - x.Second, -10, 10));
    }

    [Fact]
    public void No_link_changes_nothing()
    {
        // The same depths did well and badly.
        var mixed = new[] { 0.2, 0.8 }.SelectMany(d => new long[] { 10, 20, 30, 40, 50 }.Select(v => Story(d, v))).ToList();
        Assert.Equal(Own, WeightLearning.Advise(mixed, Own, Own).Weights);
        Assert.Equal(Own, WeightLearning.Advise([.. Enumerable.Range(0, 9).Select(_ => Story(0.5, 100))], Own, Own).Weights);
    }

    [Fact]
    public void One_viral_post_counts_as_first_place_only_and_channels_are_compared_with_themselves()
    {
        var r = WeightLearning.Results([Story(0, 10), Story(0, 20), Story(0, 1_000_000), Story(0, 5, channel: "LinkedIn"), Story(0, 9, channel: "LinkedIn")]);
        Assert.Equal([0, 0.5, 1, 0, 1], r);
    }

    [Theory]
    [InlineData(200L, 6L, null, 0.03)]
    [InlineData(0L, 0L, 0L, null)]
    [InlineData(null, 5L, 1L, null)]
    [InlineData(100L, null, null, null)]
    public void The_engagement_rate_needs_views_and_a_count(long? views, long? likes, long? comments, double? rate) => Assert.Equal(rate, MetricsDesk.Rate(views, likes, comments));

    [Fact]
    public void An_uploaded_Short_is_not_called_published()
    {
        Assert.Equal("Published 1 (LinkedIn), uploaded 1 Short to YouTube (not public yet).", StandupRules.Line(new DayWork(0, 0, 0, 0, 0, ["LinkedIn"], [], 1)));
        Assert.Equal("Set the Short's thumbnail and playlist on YouTube", ActivityText.Sentence("pack.youtube_uploaded", """{"packId":"x","extras":["Thumbnail set."]}"""));
        Assert.Equal("Uploaded the Short to YouTube", ActivityText.Sentence("pack.youtube_uploaded", """{"packId":"x","error":null}"""));
    }

    [Fact]
    public void YouTubes_own_time_says_since_when_a_Short_is_public()
    {
        DateTime T(int h) => new(2026, 12, 25, h, 0, 0, DateTimeKind.Utc);
        var p = new Publication { CreatedAt = T(9) };
        p.SeeOnYouTube("private", T(13), T(9), T(10));
        Assert.Equal((T(13), null), (p.ScheduledAt, p.PublicAt));
        p.SeeOnYouTube("public", null, T(13), T(14));
        Assert.Equal((T(13), T(13)), (p.ScheduledAt, p.PublicAt));
        p.SeeOnYouTube("public", null, null, T(20));
        Assert.Equal(T(13), p.PublicAt);
        p.SeeOnYouTube("private", null, null, T(21));
        Assert.Null(p.PublicAt);
    }
}
