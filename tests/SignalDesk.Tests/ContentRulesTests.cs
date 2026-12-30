using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using SignalDesk.Core.Content;
using SignalDesk.Core.Domain;
using SignalDesk.Infrastructure.Channels;
using SignalDesk.Infrastructure.Content;
using SignalDesk.Infrastructure.Telegram;

namespace SignalDesk.Tests;

/// <summary>Day 5: the writer's JSON shape, the finished drafts, the number check, LinkedIn escaping and who may publish.</summary>
public class ContentRulesTests
{
    private static readonly DateTime Now = new(2026, 12, 22, 10, 0, 0, DateTimeKind.Utc);

    private const string GoodPack = """
        {"linkedin":{"text":"Claude Sonnet 5.6 is out.\n\n- Same price as before\n- Better at coding\n\nWhat will you automate first?","hashtags":["AI","Automation","Claude"]},
         "script":{"hook":"Claude just got an upgrade.","beats":["What happened.","Why it matters.","What to do."],"cta":"Follow for more AI news.","headlines":["Claude 5.6 is here","Same price","Better coding"]},
         "youtube":{"title":"Claude Sonnet 5.6 and Opus 5.6 explained","description":"Anthropic released new models.","tags":["claude","ai","#anthropic"]},
         "instagram":{"caption":"Anthropic shipped Claude 5.6.","hashtags":["AI","Claude","Anthropic","Tech","AINews","Automation"]}}
        """;

    private static readonly PackSource[] Sources =
    [
        new(1, "https://techcrunch.com/2026/12/21/claude", "TechCrunch AI", "Anthropic releases Claude Sonnet 5.6 and Opus 5.6",
            "The models keep the same pricing; usage limits doubled to 1,200 messages.", 4, false),
        new(2, "https://www.youtube.com/watch?v=abc", "Gemini grounded search", "Claude 5.6 video", "A video about it.", 3, true),
        new(3, "https://simonwillison.net/2026/Dec/21/claude-5-6/", "Simon Willison", "Claude 5.6", "Notes on Claude 5.6.", 4, false),
        new(4, "https://techcrunch.com/other", "TechCrunch AI", "Same site again", "", 4, false),
        new(5, "https://explainx.ai/x", "Gemini grounded search", "Aggregator page", "", 3, true),
    ];

    private static WrittenPack Parse(string json, List<string> errors)
    {
        using var doc = JsonDocument.Parse(json);
        return ContentRules.Parse(doc.RootElement, errors)!;
    }

    [Fact]
    public void The_writer_json_is_read_and_a_missing_part_is_reported()
    {
        var errors = new List<string>();
        var pack = Parse(GoodPack, errors);
        Assert.Empty(errors);
        Assert.Equal(3, pack.ScriptBeats.Count);
        Assert.Equal("Claude Sonnet 5.6 and Opus 5.6 explained", pack.YouTubeTitle);

        var bad = new List<string>();
        using var doc = JsonDocument.Parse("""{"linkedin":{"text":"","hashtags":[]},"youtube":{},"instagram":{"caption":"x","hashtags":[]}}""");
        Assert.Null(ContentRules.Parse(doc.RootElement, bad));
        Assert.Contains("script is missing", bad);

        var empty = new List<string>();
        using var doc2 = JsonDocument.Parse(GoodPack.Replace("\"title\":\"Claude Sonnet 5.6 and Opus 5.6 explained\"", "\"title\":\"\"", StringComparison.Ordinal));
        Assert.Null(ContentRules.Parse(doc2.RootElement, empty));
        Assert.Contains("youtube.title is missing or empty", empty);
    }

    [Fact]
    public void The_pinned_comment_goes_under_the_Short_and_the_Reel_without_links_and_its_numbers_are_checked()
    {
        var pack = Parse(GoodPack.TrimEnd()[..^1] + """, "pinnedComment":"Limits doubled to 9,999 messages, see https://x.test/a\n\nHave you switched?"}""", []);
        var drafts = ContentRules.Compose(pack, ContentRules.RankLinks(Sources), LinkPlacement.Body, allowEmoji: false);
        var shown = drafts.Where(d => d.Comment.Length > 0).ToList();
        Assert.Equal([ContentChannel.YouTube, ContentChannel.Instagram], shown.Select(d => d.Channel));
        Assert.All(shown, d => Assert.Equal("Limits doubled to 9,999 messages, see\n\nHave you switched?", d.Comment));

        var stored = shown.Select(d => new Draft { Channel = d.Channel, Title = d.Title, Body = d.Body, Comment = d.Comment, Tags = [.. d.Tags] }).ToList();
        Assert.Contains("Have you switched?", FactChecker.Prompt(stored, Sources));
        Assert.Equal(2, FactChecker.Numbers(Guid.NewGuid(), stored, Sources, Now, []).Count(c => c.Verdict == ClaimVerdict.Unsupported && c.Reason.Contains("999", StringComparison.Ordinal)));
        Assert.Contains(ContentRules.Issues(ContentChannel.YouTube, "T", "B", [], [], false, [], new string('a', 301)), i => i.Contains("pinned comment", StringComparison.Ordinal));
        Assert.Equal("", Parse(GoodPack, []).PinnedComment);     // an answer without one still makes a pack
    }

    [Fact]
    public void Links_go_news_sites_first_one_per_site_video_and_search_last()
    {
        var ranked = ContentRules.RankLinks(Sources);
        Assert.Equal(new[] { "techcrunch.com", "simonwillison.net", "explainx.ai", "youtube.com" }, ranked.Select(s => ContentRules.Host(s.Url)));
    }

    [Fact]
    public void Compose_adds_the_real_links_hashtags_and_source_names()
    {
        var pack = Parse(GoodPack, []);
        var drafts = ContentRules.Compose(pack, ContentRules.RankLinks(Sources), LinkPlacement.Body, allowEmoji: false);
        Assert.Equal(4, drafts.Count);

        var li = drafts.Single(d => d.Channel == ContentChannel.LinkedIn);
        Assert.Contains("Sources:\nhttps://techcrunch.com/2026/12/21/claude\nhttps://simonwillison.net/2026/Dec/21/claude-5-6/\nhttps://explainx.ai/x", li.Body);
        Assert.EndsWith("#AI #Automation #Claude", li.Body);
        Assert.Empty(li.Comment);

        var yt = drafts.Single(d => d.Channel == ContentChannel.YouTube);
        Assert.Contains("- TechCrunch AI: https://techcrunch.com/2026/12/21/claude", yt.Body);
        Assert.Contains("anthropic", yt.Tags);   // the # is dropped from tags

        var ig = drafts.Single(d => d.Channel == ContentChannel.Instagram);
        Assert.Contains("Sources: TechCrunch AI, Simon Willison", ig.Body);
        Assert.Contains("#Anthropic", ig.Body);

        var script = drafts.Single(d => d.Channel == ContentChannel.Script);
        Assert.StartsWith("Claude just got an upgrade.\n\nWhat happened.", script.Body);
        Assert.Equal(3, script.Lines.Count);

        // Links in the first comment instead.
        var inComment = ContentRules.Compose(pack, ContentRules.RankLinks(Sources), LinkPlacement.FirstComment, false)
            .Single(d => d.Channel == ContentChannel.LinkedIn);
        Assert.DoesNotContain("https://", inComment.Body);
        Assert.StartsWith("Sources:\nhttps://techcrunch.com", inComment.Comment);
    }

    [Fact]
    public void Emoji_are_stripped_unless_the_workspace_allows_them()
    {
        var pack = Parse(GoodPack, []) with { LinkedInText = "Big news 🚀 today ✅. What do you think?" };
        var off = ContentRules.Compose(pack, [], LinkPlacement.Body, allowEmoji: false).Single(d => d.Channel == ContentChannel.LinkedIn);
        Assert.False(ContentRules.HasEmoji(off.Body));
        Assert.StartsWith("Big news today . What", off.Body);
        var on = ContentRules.Compose(pack, [], LinkPlacement.Body, allowEmoji: true).Single(d => d.Channel == ContentChannel.LinkedIn);
        Assert.Contains("🚀", on.Body);
        Assert.Contains(ContentRules.Issues(ContentChannel.LinkedIn, "", on.Body, [], [], allowEmoji: false, []), i => i.Contains("emoji"));
    }

    [Fact]
    public void Drafts_get_warnings_for_length_words_and_banned_words()
    {
        var longPost = string.Join(" ", Enumerable.Repeat("word", 400)) + "?";
        Assert.Contains(ContentRules.Issues(ContentChannel.LinkedIn, "", longPost, [], [], false, []), i => i.Contains("keep it under 1,300"));
        var shortScript = "A hook.\n\nOne beat only.";
        var scriptIssues = ContentRules.Issues(ContentChannel.Script, "", shortScript, [], ["One"], false, []);
        Assert.Contains(scriptIssues, i => i.Contains("aim for 120–150"));
        Assert.Contains(scriptIssues, i => i.Contains("use 3–4"));
        Assert.Contains(ContentRules.Issues(ContentChannel.YouTube, new string('x', 80), "d", [], [], false, []), i => i.Contains("under 70"));
        Assert.Contains(ContentRules.Issues(ContentChannel.LinkedIn, "", "A revolutionary model. Thoughts?", [], [], false, ["revolutionary"]),
            i => i.Contains("banned word"));
        Assert.Contains("over LinkedIn's", ContentRules.BlockingIssues(new string('x', 3001)).Single());
    }

    [Fact]
    public void An_invented_number_is_caught_and_real_ones_pass()
    {
        var sources = "Anthropic releases Claude Sonnet 5.6 and Opus 5.6. Usage limits doubled to 1,200 messages. A 24-hour mode.";
        var problems = FactNumbers.Unsupported("Claude 5.6 is 47% faster. It allows 1200 messages. Here are 3 things to know.", sources);
        var p = Assert.Single(problems);
        Assert.Equal("Claude 5.6 is 47% faster.", p.Sentence);
        Assert.Equal(new[] { "47" }, p.Missing);

        // Small counts, years and durations are not claims.
        Assert.Empty(FactNumbers.Claimed("Top 5 picks for 2026, explained in 60 seconds."));
        Assert.Equal(new[] { "5.6", "24" }, FactNumbers.Claimed("Opus 5.6 adds a 24-hour mode."));
        Assert.Equal(new[] { "40" }, FactNumbers.Claimed("It costs $40 a month."));
        // Links and hashtags are not read.
        Assert.Empty(FactNumbers.Claimed("See https://x.com/2026/12/99 #Top100"));
    }

    [Fact]
    public void The_number_check_flags_a_made_up_figure_in_a_draft()
    {
        var draft = new Draft { Channel = ContentChannel.LinkedIn, Body = "Anthropic shipped Sonnet 5.6.\nIt is 47% faster than before. Thoughts?" };
        var claims = FactChecker.Numbers(Guid.NewGuid(), [draft], Sources, Now, []);
        var bad = Assert.Single(claims, c => c.Verdict == ClaimVerdict.Unsupported);
        Assert.Contains("47%", bad.Text);
        Assert.Contains("47 is not in any source", bad.Reason);
        var good = Assert.Single(claims, c => c.Verdict == ClaimVerdict.Supported);
        Assert.Equal("https://techcrunch.com/2026/12/21/claude", good.SourceUrl);
    }

    // 30 Dec 2026: "Say who reports this figure" for a caption whose sentence began with "Anthropic says".
    [Theory]
    [InlineData("Anthropic says under 10 percent of devices were scanned, and that this is its own count.", "under 10 percent of devices", true)]
    [InlineData("Anthropic removed the module. Under 10 percent of devices were scanned.", "under 10 percent of devices", false)]
    [InlineData("Umber Finch says under 10 percent of devices were scanned.", "under 10 percent of devices", false)]
    [InlineData("Umber Finch counted 153 queries. Anthropic says it removed them.", "153 queries", false)]
    [InlineData("Anthropic says under 10 percent of devices were scanned.", "devices were scanned", false)]
    public void An_objection_that_nobody_is_named_falls_only_when_the_sentence_names_who_reports_the_figure(string body, string claim, bool cleared)
    {
        PackSource[] sources = [new(1, "https://example.com/a", "Example", "Module removed", "Anthropic says that under 10 percent of devices were scanned. The researcher counted 153 queries.", 4, false)];
        List<ContentClaim> claims = [new() { Channel = ContentChannel.Instagram, Text = claim, Verdict = ClaimVerdict.Unsupported, Reason = "Say who reports this figure." },
            new() { Channel = ContentChannel.Instagram, Text = "under 10 percent", Verdict = ClaimVerdict.Unsupported, Reason = "No source says this." }];
        FactChecker.Credited(claims, [new Draft { Channel = ContentChannel.Instagram, Body = body }], sources,
            ["Under 10 percent of devices were scanned (reported by Anthropic)", "The module sent 153 queries (reported by Umber Finch)"]);
        Assert.Equal(cleared ? ClaimVerdict.Supported : ClaimVerdict.Unsupported, claims[0].Verdict);
        Assert.Equal(cleared ? "https://example.com/a" : null, claims[0].SourceUrl);
        Assert.Equal(ClaimVerdict.Unsupported, claims[1].Verdict);   // any other objection stays
    }

    [Fact]
    public void The_fact_check_answer_is_read_and_supported_needs_a_source()
    {
        using var doc = JsonDocument.Parse("""
            {"claims":[
              {"draft":"linkedin","claim":"Sonnet 5.6 keeps the same price","source":1,"supported":true,"reason":"TechCrunch says so"},
              {"draft":"script","claim":"It beats GPT-9 on every test","source":null,"supported":false,"reason":"Not in any source"},
              {"draft":"youtube","claim":"Released on Monday","source":99,"supported":true,"reason":"?"},
              {"draft":"tiktok","claim":"ignored","source":1,"supported":true}
            ]}
            """);
        var claims = FactChecker.Read(doc.RootElement, Guid.NewGuid(), Sources, Now);
        Assert.Equal(3, claims.Count);
        Assert.Equal(ClaimVerdict.Supported, claims[0].Verdict);
        Assert.Equal(Sources[0].Url, claims[0].SourceUrl);
        Assert.Equal(ClaimVerdict.Unsupported, claims[1].Verdict);
        Assert.Equal(ContentChannel.Script, claims[1].Channel);
        Assert.Equal(ClaimVerdict.Unsupported, claims[2].Verdict);   // "supported" but source 99 doesn't exist
    }

    [Fact]
    public void LinkedIn_text_is_escaped_but_hashtags_stay_hashtags()
    {
        Assert.Equal(@"Claude \(Opus\) uses a\_b and C\# \@team \[1\] \<b\> x\*y \~z \|", LittleText.Escape("Claude (Opus) uses a_b and C# @team [1] <b> x*y ~z |"));
        Assert.Equal("Sources:\nhttps://x.com/a\\_b\n\n#AI #Automation", LittleText.Escape("Sources:\nhttps://x.com/a_b\n\n#AI #Automation"));
    }

    [Theory]
    [InlineData(WorkspaceKind.Real, PermissionLevel.L2, 0, true, false, PublishDecision.Publish)]
    [InlineData(WorkspaceKind.Real, PermissionLevel.L2, 1, true, false, PublishDecision.Blocked)]
    [InlineData(WorkspaceKind.Real, PermissionLevel.L1, 0, true, false, PublishDecision.ReadyOnly)]
    [InlineData(WorkspaceKind.Fictional, PermissionLevel.L2, 0, true, false, PublishDecision.ReadyOnly)]
    [InlineData(WorkspaceKind.Real, PermissionLevel.L2, 0, false, false, PublishDecision.ReadyOnly)]
    [InlineData(WorkspaceKind.Real, PermissionLevel.L2, 0, true, true, PublishDecision.ReadyOnly)]
    [InlineData(WorkspaceKind.Real, PermissionLevel.L3, 0, true, false, PublishDecision.Publish)]
    public void Who_may_publish(WorkspaceKind kind, PermissionLevel level, int unsupported, bool connected, bool expired, PublishDecision expected)
    {
        Assert.Equal(expected, PublishRules.Check(kind, level, unsupported, [], connected, expired).Decision);
    }

    [Fact]
    public void Unsupported_claims_block_before_anything_else()
    {
        var check = PublishRules.Check(WorkspaceKind.Fictional, PermissionLevel.L1, 2, [], false, false);
        Assert.Equal(PublishDecision.Blocked, check.Decision);
        Assert.Contains("2 claims have no source", check.Reason);
        Assert.Equal(PublishDecision.Blocked, PublishRules.Check(WorkspaceKind.Real, PermissionLevel.L2, 0, ["too long"], true, false).Decision);
        Assert.True(PublishRules.ExpiresSoon(Now.AddDays(6), Now));
        Assert.False(PublishRules.ExpiresSoon(Now.AddDays(30), Now));
        Assert.False(PublishRules.ExpiresSoon(Now.AddDays(-1), Now));
    }

    [Fact]
    public void Tokens_and_oauth_state_round_trip_and_tampering_is_refused()
    {
        var protector = new TokenProtector(new EphemeralDataProtectionProvider());
        var stored = protector.Protect("secret-token-123");
        Assert.DoesNotContain("secret-token-123", stored);
        Assert.Equal("secret-token-123", protector.Unprotect(stored));

        var state = protector.ProtectState("ws|user|nonce", TimeSpan.FromMinutes(15));
        Assert.Equal("ws|user|nonce", protector.UnprotectState(state));
        Assert.Null(protector.UnprotectState(state[..^4] + "AAAA"));
        Assert.Null(protector.UnprotectState("not-a-state"));
        Assert.Null(protector.UnprotectState(protector.ProtectState("old", TimeSpan.FromSeconds(-1))));
    }

    [Fact]
    public void Pack_callbacks_round_trip_and_topic_callbacks_are_not_mistaken_for_them()
    {
        var id = Guid.NewGuid();
        var data = PackCards.Buttons(id, true, "31 Dec, 12:00 IST", true).Concat(PackCards.TextUndo(id)).SelectMany(r => r).Select(b => b.CallbackData).ToList();
        Assert.All(data, d => Assert.True(d.Length <= 64));
        Assert.Equal((PackCards.Approve, id), PackCards.ParseCallback(data[0]));
        Assert.All(data, d => Assert.Equal(id, PackCards.ParseCallback(d)!.Value.PackId));
        Assert.DoesNotContain(PackCards.Buttons(id, canApprove: false).SelectMany(r => r), b => PackCards.ParseCallback(b.CallbackData)!.Value.Action is PackCards.Approve or PackCards.PostNow);
        var video = PackCards.VideoButtons(id, "31 Dec, 18:00 IST").Concat(PackCards.VideoUndo(id)).SelectMany(r => r).Select(b => b.CallbackData).ToList();
        Assert.All(video, d => Assert.Equal(id, PackCards.ParseVideoCallback(d)!.Value.CompositionId));
        Assert.All(video, d => Assert.Null(PackCards.ParseCallback(d)));
        Assert.Null(PackCards.ParseCallback($"tp:{id:N}"));
        Assert.Null(TopicCards.ParseCallback($"pa:{id:N}"));
    }

    [Fact]
    public void The_template_writer_makes_a_valid_pack_from_a_topic_card()
    {
        var topic = new Topic { Title = "OpenAI pauses EIM1 testing", WhatHappened = "OpenAI suspended its EIM1 agents.", WhyItMatters = "Agents can drift. Watch out.", Angle = "Add guardrails." };
        var workspace = new Workspace { Slug = "x", Name = "X" };
        var pack = ContentWriter.Template(new WriterInput(workspace, new BrandProfile { DefaultHashtags = ["#AIAutomation"] }, new ContentSettings(), topic, Sources));
        var drafts = ContentRules.Compose(pack, ContentRules.RankLinks(Sources), LinkPlacement.Body, false);
        Assert.Contains("#AIAutomation #AI #AINews", drafts.Single(d => d.Channel == ContentChannel.LinkedIn).Body);
        Assert.Contains("- OpenAI suspended its EIM1 agents.", drafts.Single(d => d.Channel == ContentChannel.LinkedIn).Body);
        Assert.Equal(3, drafts.Single(d => d.Channel == ContentChannel.Script).Lines.Count);
        Assert.Contains("Watch out", ContentWriter.Prompt(new WriterInput(workspace, null, new ContentSettings(), topic, Sources), []));
    }

    [Theory]
    [InlineData("Have you ever tested an AI model on encryption tasks?графі", "Have you ever tested an AI model on encryption tasks?")]
    [InlineData("It works well.的 Try it.", "It works well. Try it.")]
    [InlineData("The Яндекс team made it, as its own post says.", "The Яндекс team made it, as its own post says.")]
    [InlineData("Claude अब और तेज़ है. ಕನ್ನಡ too, naïve café.", "Claude अब और तेज़ है. ಕನ್ನಡ too, naïve café.")]
    public void Leftover_letters_of_another_alphabet_are_removed(string text, string expected) => Assert.Equal(expected, StrayLetters.Remove(text));
}
