using SignalDesk.Core.Media;
using SignalDesk.Infrastructure.Media;

namespace SignalDesk.Tests;

/// <summary>Day 9: the thumbnail's words and its ffmpeg/ASS layout (channel format: label pill, three-line headline, teal pill).</summary>
public class ThumbnailTests
{
    [Fact]
    public void Numbers_on_the_thumbnail_must_come_from_the_title_or_script()
    {
        var ok = new ThumbnailText("ANTHROPIC · CLAUDE 5.6", "Sonnet and Opus", "5.6 IS OUT", "same price", "2x usage, smarter coding");
        Assert.Empty(ThumbnailRules.Problems(ok, "Claude Sonnet 5.6 and Opus 5.6 ... a 2x usage limit"));
        var invented = ok with { Highlight = "40% FASTER" };
        Assert.Contains(ThumbnailRules.Problems(invented, "Claude Sonnet 5.6"), p => p.Contains("40"));
        Assert.Contains(ThumbnailRules.Problems(ok with { Highlight = "" }, "5.6 2x"), p => p.Contains("highlight"));
    }

    [Fact]
    public void Clean_trims_to_the_limits_and_upper_cases_the_label()
    {
        var t = ThumbnailRules.Clean(new ThumbnailText("  openai · gpt-6.3  astra ", "AI that works", "24 HOURS on one long task", "on ONE task", "What it means for developers and builders today"));
        Assert.Equal("OPENAI · GPT-6.3 ASTRA", t.Label);
        Assert.True(t.Highlight.Length <= ThumbnailRules.HighlightMax);
        Assert.True(t.Pill.Length <= ThumbnailRules.PillMax);
        Assert.Empty(ThumbnailRules.Problems(t, "GPT-6.3 24 hours"));
    }

    [Fact]
    public void Without_Gemini_the_title_is_cut_into_label_and_headline()
    {
        var t = ThumbnailRules.FromTitle("Anthropic releases Claude Sonnet 5.6 and Opus 5.6");
        Assert.Equal("ANTHROPIC", t.Label);
        Assert.Equal("CLAUDE SONNET", t.Highlight);
        Assert.Equal(("releases", "5.6 and Opus 5.6"), (t.Top, t.Bottom));
        Assert.Empty(ThumbnailRules.Problems(t, "Anthropic releases Claude Sonnet 5.6 and Opus 5.6"));
    }

    [Fact]
    public void The_thumbnail_is_one_ffmpeg_run_with_face_gradients_libass_text_and_the_mark()
    {
        var fonts = new ThumbnailFonts("/nope/Lato-Black.ttf", "/nope/Lato-Bold.ttf", "Lato Black", "Lato", "Lato Heavy");
        var spec = new ThumbnailSpec(new ThumbnailText("OPENAI · GPT-6.3 ASTRA", "AI that works", "24 HOURS", "on ONE task", "What it means for developers"),
            "/tmp/x/face.mp4", 0.3, "#0F766E", "/app/assets/brand/icon.png", fonts, "/tmp/x", "/tmp/x/thumbnail.jpg");
        var job = ThumbnailCommands.Build(spec);
        Assert.Equal("/tmp/x/thumbnail.jpg", job.Output);
        Assert.Contains("/tmp/x/face.mp4", job.Args);
        var graph = job.Args[job.Args.ToList().IndexOf("-filter_complex") + 1];
        Assert.Contains("subtitles=filename=/tmp/x/thumbnail.ass", graph);
        Assert.Contains("crop=1080:1920", graph);
        var ass = Assert.Single(job.Files).Text;
        Assert.Contains(@"\p1}m ", ass);                                 // the two pills are drawings
        Assert.Contains("&H0024BFFB", ass);                               // yellow (BGR)
        Assert.Contains("&H006E760F", ass);                               // the workspace accent for the teal pill
        Assert.Contains("24 HOURS", ass);
        Assert.Contains("Style: High,Lato Black,150", ass);

        // No face (voice-only workspaces): a dark background instead.
        var plain = ThumbnailCommands.Build(spec with { Face = null });
        Assert.Contains(plain.Args, a => a.StartsWith("color=c=0x0B1220", StringComparison.Ordinal));
    }

    [Fact]
    public void Long_lines_shrink_to_fit_and_pills_are_rounded()
    {
        Assert.Equal(150, ThumbnailCommands.Fit("CLAUDE", 150, 960, "/nope.ttf"));
        Assert.True(ThumbnailCommands.Fit("A MUCH LONGER HIGHLIGHT LINE", 150, 960, "/nope.ttf") < 150);
        var path = ThumbnailCommands.PillPath(600, 68);
        Assert.StartsWith("m 34 0 l 566 0 b", path);
        Assert.Equal("&H0024BFFB", ThumbnailCommands.Bgr("#FBBF24"));
    }
}
