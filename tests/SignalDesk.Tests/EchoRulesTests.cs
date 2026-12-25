using SignalDesk.Core.Content;
using SignalDesk.Core.Domain;
using SignalDesk.Core.Echo;
using SignalDesk.Infrastructure.Echo;
using SignalDesk.Infrastructure.Integrations;

namespace SignalDesk.Tests;

/// <summary>Day 11: the wording of the stand-up, the L3 rules and the cost arithmetic. No database.</summary>
public class EchoRulesTests
{
    private static readonly DateOnly Friday = new(2026, 12, 25);

    [Fact]
    public void A_stand_up_says_what_happened_in_plain_words()
    {
        Assert.Equal("Read 52 new stories, shortlisted 6, 1 picked by you, drafted 3, made 1 Short, published 3 (LinkedIn ×2, YouTube).",
            StandupRules.Line(new DayWork(52, 6, 1, 3, 1, ["LinkedIn", "YouTube", "LinkedIn"], [])));
        Assert.Equal("Read 1 new story, 1 failed to publish (Instagram).", StandupRules.Line(DayWork.None with { Stories = 1, Failed = ["Instagram"] }));
        Assert.Equal("Nothing to report.", StandupRules.Line(DayWork.None));
        var s = StandupRules.Compose(Friday, DayWork.None, DayWork.None,
            [new("Instagram", "B", new DateTime(2026, 12, 26, 19, 0, 0)), new("YouTube", "A", new DateTime(2026, 12, 25, 18, 30, 0))], [], null);
        Assert.Equal(["YouTube: A, today at 18:30", "Instagram: B, 26 Dec at 19:00"], s.Next);
    }

    [Fact]
    public void The_telegram_stand_up_escapes_titles_and_links_to_the_work()
    {
        var text = EchoReporter.StandupMessage("Ws", new Standup(Friday, "Y.", "T.", [], [new("Approve the LinkedIn post: a <b> & c", "/studio?pack=1")], "Echo is paused."), "https://desk.test");
        Assert.Contains("Fri 25 Dec", text);
        Assert.Contains("⏸ Echo is paused.", text);
        Assert.Contains("<a href=\"https://desk.test/studio?pack=1\">Approve the LinkedIn post: a &lt;b&gt; &amp; c</a>", text);
        Assert.Contains("All clear", EchoReporter.StandupMessage("Ws", new Standup(Friday, "Y.", "T.", [], [], null), "https://desk.test"));
    }

    private static AutoPostRules.Input Good => new(WorkspaceKind.Real, PermissionLevel.L3, false, true, "gemini:x", "gemini+numbers", 95, "n8n adds a new node", ["n8n"], false);

    [Fact]
    public void Echo_posts_by_itself_only_when_every_condition_holds()
    {
        Assert.Null(AutoPostRules.WhyNot(Good));
        AutoPostRules.Input[] no =
        [
            Good with { Level = PermissionLevel.L2 }, Good with { Level = PermissionLevel.L1 }, Good with { Kind = WorkspaceKind.Fictional }, Good with { Paused = true },
            Good with { Ready = false }, Good with { WrittenBy = "template" }, Good with { CheckedBy = "numbers" }, Good with { Trust = 89 }, Good with { Trust = null },
            Good with { AllowedTopics = [] }, Good with { AllowedTopics = ["claude"] }, Good with { AllowedTopics = ["n8"] }, Good with { OtherPostThatDay = true },
        ];
        Assert.All(no, i => Assert.NotNull(AutoPostRules.WhyNot(i)));
    }

    [Theory]
    [InlineData(6, 45, 25, 9, 0)]
    [InlineData(11, 10, 25, 11, 40)]
    [InlineData(19, 45, 26, 9, 0)]
    [InlineData(23, 50, 26, 9, 0)]
    public void An_automatic_post_goes_out_in_daytime_after_half_an_hours_notice(int hour, int minute, int day, int dueHour, int dueMinute) =>
        Assert.Equal(new DateTime(2026, 12, day, dueHour, dueMinute, 0), AutoPostRules.DueLocal(new DateTime(2026, 12, 25, hour, minute, 0)));

    [Fact]
    public void Weeks_and_days_follow_the_workspace_time_zone()
    {
        Assert.Equal(new DateOnly(2026, 12, 21), LocalTime.Monday(Friday));
        Assert.Equal(new DateOnly(2026, 12, 21), LocalTime.Monday(new DateOnly(2026, 12, 27)));
        Assert.Equal(new DateOnly(2026, 12, 28), LocalTime.Monday(new DateOnly(2026, 12, 28)));
        var (from, to) = LocalTime.Range(Friday, 1, "Asia/Kolkata");
        Assert.Equal(new DateTime(2026, 12, 24, 18, 30, 0, DateTimeKind.Utc), from);
        Assert.Equal(TimeSpan.FromHours(24), to - from);
        Assert.False(LocalTime.TryTime("6pm", out _));
        Assert.False(LocalTime.TryTime("25:00", out _));
    }

    [Fact]
    public void Gemini_costs_follow_the_price_list_and_searches_are_free_up_to_the_monthly_limit()
    {
        var g = new GeminiOptions();
        Assert.Equal(2.80m, g.Usd(1_000_000, 1_000_000));
        Assert.Equal(0m, g.SearchUsd(100, 5));
        Assert.Equal(0.028m, g.SearchUsd(4999, 3));
        Assert.Equal(0.042m, g.SearchUsd(9000, 3));
    }

    [Fact]
    public void Nothing_can_be_published_while_Echo_is_paused() =>
        Assert.Equal(PublishDecision.Blocked, PublishRules.Check(WorkspaceKind.Real, PermissionLevel.L2, 0, [], true, false, paused: true).Decision);

    [Theory]
    [InlineData("a@example.com", true)]
    [InlineData("Name <a@example.com>", false)]
    [InlineData("a@localhost", false)]
    [InlineData("nobody", false)]
    public void Report_addresses_are_checked(string address, bool ok) => Assert.Equal(ok, EchoReporter.ValidEmail(address));
}
