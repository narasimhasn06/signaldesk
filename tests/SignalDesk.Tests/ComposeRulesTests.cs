using System.Text.Json;
using SignalDesk.Core.Media;
using SignalDesk.Infrastructure.Media;

namespace SignalDesk.Tests;

/// <summary>Day 7: caption timing, chunks and .ass file, beats and card text, and the ffmpeg commands of the composer.</summary>
public class ComposeRulesTests
{
    /// <summary>An ElevenLabs-style alignment of <paramref name="spoken"/> with every character 0.1 s long.</summary>
    private static string Alignment(string spoken) => JsonSerializer.Serialize(new Dictionary<string, object>
    {
        ["characters"] = spoken.Select(c => c.ToString()).ToArray(),
        ["character_start_times_seconds"] = spoken.Select((_, i) => i * 0.1).ToArray(),
        ["character_end_times_seconds"] = spoken.Select((_, i) => (i + 1) * 0.1).ToArray(),
    });

    [Fact]
    public void Spoken_words_come_from_the_character_alignment()
    {
        var words = ComposeRules.SpokenWords(Alignment("Hi L L Ms now"));
        Assert.Equal(new[] { "Hi", "L", "L", "Ms", "now" }, words.Select(w => w.Text));
        Assert.Equal(0.7, words[3].Start, 3);
        Assert.Equal(0.9, words[3].End, 3);
        Assert.Empty(ComposeRules.SpokenWords("not json"));
        Assert.Empty(ComposeRules.SpokenWords("{}"));
    }

    [Fact]
    public void Written_words_take_the_time_of_their_pronunciation()
    {
        var rules = MediaRules.ParsePronunciations(MediaRules.DefaultPronunciations);
        var words = ComposeRules.TimeWords("Hi LLMs now", ComposeRules.SpokenWords(Alignment("Hi L L Ms now")), rules, 2);
        Assert.Equal(new[] { "Hi", "LLMs", "now" }, words.Select(w => w.Text));
        Assert.Equal(0.3, words[1].Start, 3);
        Assert.Equal(0.9, words[1].End, 3);
        Assert.Equal(1.3, words[2].End, 3);
    }

    [Fact]
    public void Without_a_usable_alignment_words_share_the_time_by_length()
    {
        var words = ComposeRules.TimeWords("a bb ccc", [], [], 2);
        Assert.Equal(0.0, words[0].Start, 3);
        Assert.Equal(0.444, words[0].End, 3);
        Assert.Equal(1.111, words[2].Start, 3);
        Assert.Equal(2.0, words[2].End, 3);
    }

    [Fact]
    public void Captions_show_at_most_four_words_or_24_characters_and_break_at_sentences()
    {
        CaptionWord W(string t) => new(t, 0, 0);
        var chunks = ComposeRules.Chunks("Claude Sonnet 5.6 and Opus 5.6 just dropped. Subscribers also get doubled limits".Split(' ').Select(W).ToList());
        Assert.Equal(new[] { 4, 4, 3, 2 }, chunks.Select(c => c.Words.Count));
        Assert.Equal("dropped.", chunks[1].Words[^1].Text);
        Assert.Equal("doubled", chunks[3].Words[0].Text);
    }

    [Fact]
    public void The_ass_file_highlights_the_spoken_word()
    {
        var chunk = new CaptionChunk([new CaptionWord("Hello", 1.0, 1.3), new CaptionWord("world", 1.4, 1.8)]);
        var ass = ComposeRules.Ass([chunk], "Noto Sans", "#2DD4BF");
        Assert.Contains("PlayResX: 1080", ass);
        Assert.Contains("Style: Cap,Noto Sans,76,", ass);
        Assert.Contains(@"Dialogue: 0,0:00:01.00,0:00:01.40,Cap,,0,0,0,,{\c&HBFD42D&}Hello{\c&HFFFFFF&} world", ass);
        Assert.Contains(@"Dialogue: 0,0:00:01.40,0:00:01.95,Cap,,0,0,0,,Hello {\c&HBFD42D&}world{\c&HFFFFFF&}", ass);
        Assert.Equal("1:02:05.46", ComposeRules.AssTime(3725.456));
        Assert.Equal("0:00:01.50", ComposeRules.AssTime(1.5));
        Assert.Equal("&H6E760F&", ComposeRules.AssColour("#0F766E"));
        Assert.Equal("#0F766E", ComposeRules.NormaliseHex("0f766e"));
        Assert.Null(ComposeRules.NormaliseHex("red"));
    }

    [Fact]
    public void Body_paragraphs_become_timed_beats_with_headlines()
    {
        const string body = "First beat here.\n\nSecond beat now.";
        var words = ComposeRules.TimeWords(body, ComposeRules.SpokenWords(Alignment("First beat here. Second beat now.")), [], 3.4);
        var beats = ComposeRules.Beats(body, words, ["Line one"], 3.4);
        Assert.Equal(2, beats.Count);
        Assert.Equal(("Line one", 0.0), (beats[0].Headline, beats[0].Start));
        Assert.Equal(1.7, beats[0].End, 3);
        Assert.Equal("Second beat now.", beats[1].Headline);
        Assert.Equal(3.4, beats[1].End, 3);
    }

    // The Short of 30 Dec 2026: "Anthropic Says Enterprise Was Skipped" stood on the screen during the advice.
    [Fact]
    public void With_more_headlines_than_beats_each_card_shows_the_one_that_fits_what_is_said()
    {
        const string body = "Users called the undisclosed Umber Finch module spyware. Developer WildVariable caught it running 153 native system queries and building a 136-field report.\n\n"
            + "Anthropic says the fraud-prevention test never read chats, and skipped team and enterprise accounts.\n\nKeep personal AI desktop apps off sensitive machines, and audit what local tools can query today.";
        string[] Cards(params string[] lines) => [.. ComposeRules.Beats(body, [], lines, 40).Select(b => b.Headline)];
        string[] right = ["153 System Queries, 136 Data Fields", "Anthropic Says Enterprise Was Skipped", "Audit Your Desktop AI Apps Today"];
        Assert.Equal(right, Cards(["Claude Desktop Scanner Removed", .. right]));
        Assert.Equal(right, Cards([.. right, "Follow for more"]));
        Assert.Equal(right, Cards(right));
        Assert.Equal(["One", "Two", "Three"], Cards("One", "Two", "Three", "Four"));   // nothing fits: in order, as before
    }

    [Fact]
    public void Key_numbers_and_headline_sizes()
    {
        Assert.Equal("2x", ComposeRules.KeyNumber("Anthropic doubled 2x usage"));
        Assert.Null(ComposeRules.KeyNumber("noticeably improved 3D skills"));
        Assert.Equal("$20", ComposeRules.KeyNumber("costs $20 a month"));
        Assert.Equal("40%", ComposeRules.KeyNumber("up 40% now"));
        Assert.Equal("23 GiB", ComposeRules.KeyNumber("A new project called Inferrax says yes, in about 23 GiB of RAM."));
        Assert.Equal("24 hours", ComposeRules.KeyNumber("it can work for 24 hours."));
        Assert.Equal("$1,200", ComposeRules.KeyNumber("in 3 steps it saves $1,200, they say"));
        Assert.Equal("23GB", ComposeRules.KeyNumber("needs 23GB of memory")?.Replace(" ", ""));
        Assert.Null(ComposeRules.KeyNumber("written in Rust and Metal 4.1, in 2026"));
        Assert.Equal(new[] { "Claude 5.6 is", "here and it", "costs the same" }, ComposeRules.Wrap("Claude 5.6 is here and it costs the same", 16));
        var (size, lines) = ComposeRules.FitHeadline("Claude 5.6 is here");
        Assert.Equal(104, size);
        Assert.Equal(new[] { "Claude 5.6 is", "here" }, lines);
    }

    [Fact]
    public void The_final_command_joins_cards_and_faces_and_mixes_voice_and_music()
    {
        var plan = new ComposePlan(
            [new Segment(false, "/t/intro.png", 1.5), new Segment(true, "/t/hook-face.mp4", 4), new Segment(false, "/t/beat1.png", 3.9), new Segment(false, "/t/end.png", 2)],
            [new VoicePart(null, 1.5), new VoicePart("/t/hook.mp3", 4), new VoicePart("/t/body.mp3", 3.9), new VoicePart(null, 2)],
            "/t/bar.png", "/t/captions.ass", "/data/music/m.mp3", "/t/short.mp4");
        var args = ComposeCommands.Final(plan).Args;
        var filter = args[args.ToList().IndexOf("-filter_complex") + 1];

        Assert.Equal("/t/short.mp4", args[^1]);
        Assert.Equal(new[] { "-t", "11.4" }, args.Skip(args.Count - 3).Take(2));
        // Every decoder, the filters and the encoder are held to two threads (memory on a shared host).
        Assert.Equal(5, args.Count(a => a == "-threads"));
        Assert.Equal("2", args[args.ToList().IndexOf("-threads:v") + 1]);
        Assert.Equal("2", args[args.ToList().IndexOf("-filter_complex_threads") + 1]);
        Assert.Equal("-stream_loop", args[args.ToList().IndexOf("/data/music/m.mp3") - 3]);
        Assert.Contains("[0:v]scale=1080:1920,setsar=1,fps=30,format=yuv420p,trim=duration=1.5,setpts=PTS-STARTPTS[v0]", filter);
        Assert.Contains("[f1][4:v]overlay=0:0,format=yuv420p[v1]", filter);
        Assert.Contains("[v0][v1][v2][v3]concat=n=4:v=1:a=0[vc]", filter);
        Assert.Contains("[vc]subtitles=filename=/t/captions.ass[vout]", filter);
        Assert.Contains("[5:a]aresample=44100,aformat=channel_layouts=stereo,apad,atrim=duration=4,asetpts=N/SR/TB[a1]", filter);
        Assert.Contains("anullsrc=r=44100:cl=stereo,atrim=duration=1.5[a0]", filter);
        Assert.Contains("[voice]asplit=2[vm][vk];[vm]loudnorm=I=-14:TP=-1.5:LRA=11,aresample=44100[vn]", filter);
        Assert.Contains("[7:a]aresample=44100,aformat=channel_layouts=stereo,atrim=duration=11.4,loudnorm=I=-29:TP=-2:LRA=7,aresample=44100,afade=t=in:d=1,afade=t=out:st=9.9:d=1.5[bedraw]", filter);
        Assert.Contains("[bedraw][vk]sidechaincompress=threshold=0.03:ratio=6:attack=15:release=350[bed]", filter);
        Assert.Contains("[vn][bed]amix=inputs=2:duration=first:normalize=0,alimiter=limit=0.9:level=disabled,aresample=44100[aout]", filter);

        var quiet = ComposeCommands.Final(plan with { MusicPath = null }).Args;
        Assert.Contains("[voice]loudnorm=I=-14:TP=-1.5:LRA=11,aresample=44100[aout]", quiet[quiet.ToList().IndexOf("-filter_complex") + 1]);
        Assert.DoesNotContain("-stream_loop", quiet);
    }

    [Fact]
    public void Cards_read_their_text_from_files()
    {
        var style = new CardStyle("#0F766E", "Narasimha SN", "AI news · 22 Dec 2026", new FontSet("/f/b.ttf", "/f/r.ttf", "/f/hi.ttf"));
        var job = ComposeCommands.BeatCard(style, new Beat(1, "Body.", 0, 3, "Claude 5.6 is here", "2x"), 3, "Sources: A · B", "/t", "/t/beat1.png");
        Assert.Equal("/t/beat1.png", job.Output);
        var vf = job.Args[job.Args.ToList().IndexOf("-vf") + 1];
        Assert.Contains("drawbox=x=0:y=0:w=iw:h=120:color=0x0F766E:t=fill", vf);
        Assert.Contains("textfile=/t/b1-h0.txt", vf);
        Assert.Contains(job.Files, f => f.Path == "/t/b1-h0.txt" && f.Text == "Claude 5.6 is");
        Assert.Contains(job.Files, f => f.Text == "NARASIMHA SN");
        Assert.Contains(job.Files, f => f.Text == "2x");
        Assert.Equal("#579F9A", ComposeCommands.Light("#0F766E"));
        Assert.Equal("0x0F766E@0.5", ComposeCommands.Hex("#0f766e@0.5"));
        Assert.Equal(@"C\:/x/y", ComposeCommands.FilterPath(@"C:\x\y"));
    }

    [Fact]
    public void Hindi_card_text_goes_through_libass_so_latin_names_still_show()
    {
        var style = new CardStyle("#EA580C", "Kodu Labs", "AI news · 22 Dec 2026", new FontSet("/f/b.ttf", "/f/r.ttf", "/f/hi.ttf"));
        var job = ComposeCommands.TitleCard(style, "hook", "", "चलिए अभी Claude Sonnet 5.6 को बेंचमार्क करते हैं।", null, true, "/t", "/t/hook.png");
        var vf = job.Args[job.Args.ToList().IndexOf("-vf") + 1];
        Assert.Contains("subtitles=filename=/t/hook-title.ass", vf);
        Assert.DoesNotContain("/f/hi.ttf", vf);
        var ass = Assert.Single(job.Files, f => f.Path == "/t/hook-title.ass").Text;
        Assert.Contains("Style: Card,Noto Sans,", ass);
        Assert.Contains("Claude Sonnet", ass);
    }

    [Fact]
    public void The_end_screen_puts_title_and_handles_on_the_subscribe_background()
    {
        var style = new CardStyle("#0F766E", "Narasimha SN", "AI news · 22 Dec 2026", new FontSet("/f/b.ttf", "/f/r.ttf", "/f/hi.ttf"));
        var job = ComposeCommands.EndScreen(style, "/app/assets/brand/end-screen.png", "Daily AI signals", "for developers & builders",
            ["YouTube  @narasimha-automation", "Instagram  @narasimha.automation", "ignored third line"], "/t", "/t/end.png");
        Assert.Equal(new[] { "-y", "-loglevel", "error", "-i", "/app/assets/brand/end-screen.png" }, job.Args.Take(5));
        Assert.Equal("/t/end.png", job.Output);
        Assert.Equal(new[] { "Daily AI signals", "for developers & builders", "YouTube  @narasimha-automation", "Instagram  @narasimha.automation" },
            job.Files.Select(f => f.Text));
        Assert.Contains("x=(w-tw)/2:y=1265", job.Args[job.Args.ToList().IndexOf("-vf") + 1]);
    }
}
