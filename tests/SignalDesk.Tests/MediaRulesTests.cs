using SignalDesk.Core.Media;
using SignalDesk.Infrastructure.Media;

namespace SignalDesk.Tests;

/// <summary>Day 6: script parts, pronunciations, polling back-off, cost maths, clip choice and cut, R2 signing.</summary>
public class MediaRulesTests
{
    [Fact]
    public void A_script_splits_into_hook_body_and_close_by_paragraph()
    {
        var p = MediaRules.Split("Hook line here.\n\nBeat one.\nStill beat one.\n\nBeat two.\n\nFollow for more.");
        Assert.Equal("Hook line here.", p.Hook);
        Assert.Equal("Beat one. Still beat one.\n\nBeat two.", p.Body);
        Assert.Equal("Follow for more.", p.Close);
        Assert.Equal(new[] { "hook", "body", "close" }, p.All().Select(x => x.Name));
    }

    [Fact]
    public void Without_blank_lines_the_first_and_last_sentences_are_hook_and_close()
    {
        var p = MediaRules.Split("First. Middle one! Middle two? Last.");
        Assert.Equal(("First.", "Middle one! Middle two?", "Last."), (p.Hook, p.Body, p.Close));
        Assert.Equal(new[] { "hook", "close" }, MediaRules.Split("Only. Two.").All().Select(x => x.Name));
        Assert.Equal("", MediaRules.Split("   ").Hook);
    }

    [Fact]
    public void Pronunciations_replace_whole_words_longest_first()
    {
        var rules = MediaRules.ParsePronunciations(MediaRules.DefaultPronunciations);
        Assert.Equal("Two L L Ms beat one L L M, built with dot net and n eight n.",
            MediaRules.Pronounce("Two LLMs beat one LLM, built with .NET and n8n.", rules));
        Assert.Equal("ASP.NET and APIKEY stay", MediaRules.Pronounce("ASP.NET and APIKEY stay", rules));
        Assert.Empty(MediaRules.ValidatePronunciations(MediaRules.DefaultPronunciations.ToList()));
        Assert.Single(MediaRules.ValidatePronunciations(["no equals sign"]));
        Assert.Single(MediaRules.ValidatePronunciations(Enumerable.Range(0, 41).Select(i => $"w{i}=x").ToList()));
    }

    [Fact]
    public void Polling_backs_off_to_30_seconds_and_fits_the_limit()
    {
        Assert.Equal(TimeSpan.FromSeconds(5), MediaRules.PollDelay(0));
        Assert.Equal(TimeSpan.FromSeconds(7.5), MediaRules.PollDelay(1));
        Assert.Equal(TimeSpan.FromSeconds(30), MediaRules.PollDelay(10));
        var n = MediaRules.PollsWithin(TimeSpan.FromMinutes(20));
        var total = Enumerable.Range(0, n).Sum(i => MediaRules.PollDelay(i).TotalSeconds);
        Assert.InRange(total, 1170, 1200);
    }

    [Fact]
    public void Costs_round_up_and_convert_to_dollars()
    {
        Assert.Equal(131, MediaRules.TtsCredits(131, 1.0));
        Assert.Equal(1080, MediaRules.LipsyncCredits(4.0, 270));
        Assert.Equal(1148, MediaRules.LipsyncCredits(4.25, 270));
        Assert.Equal(0.1804m, MediaRules.Usd(1080, 0.000167m));
    }

    [Fact]
    public void A_pack_always_gets_the_same_clip_and_cuts_fit_the_clip()
    {
        var clips = new[] { "base-01.mp4", "base-02.mp4", "base-03.mp4" };
        var id = Guid.NewGuid();
        Assert.Equal(MediaRules.PickClip(clips, id), MediaRules.PickClip(clips, id));
        Assert.Contains(MediaRules.PickClip(clips, id), clips);
        Assert.Null(MediaRules.PickClip([], id));

        Assert.Equal(new ClipCut(3, 4, 30, 4), MediaRules.Cut(60, 3.6, 3.6));
        var tight = MediaRules.Cut(12, 4.6, 4.6)!;      // too short for the half-way close: it follows the hook
        Assert.True(tight.CloseStart >= tight.HookStart + tight.HookLength);
        Assert.True(tight.CloseStart + tight.CloseLength <= 12);
        Assert.Null(MediaRules.Cut(6, 4, 4));
    }

    [Fact]
    public void R2_uploads_are_signed_with_SigV4_for_region_auto()
    {
        var headers = R2Storage.Sign("PUT", "acct.r2.cloudflarestorage.com", "/signaldesk-media/raw/a/b/hook.mp3", "hello"u8.ToArray(),
            "AKIDTEST", "secret-test", new DateTime(2026, 12, 22, 10, 30, 0, DateTimeKind.Utc)).ToDictionary(h => h.Name, h => h.Value);
        Assert.Equal("20261222T103000Z", headers["x-amz-date"]);
        Assert.Equal("2cf24dba5fb0a30e26e83b2ac5b9e29e1b161e5c1fa7425e73043362938b9824", headers["x-amz-content-sha256"]);
        // Expected value computed independently (Python hmac/hashlib) from the same canonical request.
        Assert.Equal("AWS4-HMAC-SHA256 Credential=AKIDTEST/20261222/auto/s3/aws4_request, SignedHeaders=host;x-amz-content-sha256;x-amz-date, "
            + "Signature=dc71781b8cd14731c3b569ae3f661e427e271b693e1b0ff7a19b18f8ee4c67b7", headers["Authorization"]);
    }
}
