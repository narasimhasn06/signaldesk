using System.Globalization;
using SignalDesk.Core.Media;

namespace SignalDesk.Infrastructure.Media;

/// <summary>Font files for the cards: Latin bold and regular, and a bold face for the Short's own script (Devanagari, Kannada).</summary>
public sealed record FontSet(string Bold, string Regular, string ScriptBold);

/// <summary>A text file the command reads (drawtext's textfile=), so card text never needs filter escaping.</summary>
public sealed record TextFile(string Path, string Text);

/// <summary>An ffmpeg run: its arguments (the output path is always last) and the text files to write first.</summary>
public sealed record FfmpegJob(IReadOnlyList<string> Args, IReadOnlyList<TextFile> Files)
{
    public string Output => Args[^1];
}

/// <summary>What every card of one Short shares.</summary>
public sealed record CardStyle(string Accent, string Workspace, string DateLine, FontSet Fonts, string Background = "#0B1220");

/// <summary>A piece of the timeline: a card (still image) or a face clip (video, shown with the top bar over it).</summary>
public sealed record Segment(bool IsVideo, string Path, double Duration);

/// <summary>A piece of the voice track: a part's audio, or silence (null path) under the intro and end cards.</summary>
public sealed record VoicePart(string? Path, double Duration);

public sealed record ComposePlan(IReadOnlyList<Segment> Video, IReadOnlyList<VoicePart> Voice, string BarPng, string AssPath,
    string? MusicPath, string Output, double MusicDb = -15);

/// <summary>
/// Builds the ffmpeg commands of the Day 7 composer: one per card (a 1080×1920 PNG drawn with drawtext) and one for
/// the final Short (cards and face clips joined, captions burned in, voice + music mixed and loudness-normalised).
/// Pure functions: the paths come in, the arguments go out.
/// </summary>
public static class ComposeCommands
{
    public const int Width = 1080;
    public const int Height = 1920;
    public const int Fps = 30;
    public const int BarHeight = 120;

    /// <summary>A body beat: number, headline, the beat's key figure, and the sources at the bottom.</summary>
    public static FfmpegJob BeatCard(CardStyle s, Beat beat, int beats, string footer, string dir, string output)
    {
        var files = new List<TextFile>();
        var light = Light(s.Accent);
        var f = new List<string>(TopBar(s, dir, "beat" + beat.Number, files));
        f.Add(Text(s.Fonts.Bold, Write(files, dir, $"b{beat.Number}-n", $"{beat.Number:00} / {beats:00}"), 56, light, "80", "430"));
        f.Add($"drawbox=x=80:y=510:w=120:h=8:color={Hex(light)}:t=fill");
        var (size, lines) = ComposeRules.FitHeadline(beat.Headline);
        var y = 580;
        for (var i = 0; i < lines.Count; i++, y += (int)(size * 1.2))
            f.Add(Text(s.Fonts.Bold, Write(files, dir, $"b{beat.Number}-h{i}", lines[i]), size, "#FFFFFF", "80", Num(y)));
        if (beat.KeyNumber is { Length: > 0 } key && !beat.Headline.Contains(key, StringComparison.Ordinal))
            f.Add(Text(s.Fonts.Bold, Write(files, dir, $"b{beat.Number}-k", key), Math.Clamp((int)(920 / (key.Length * 0.62)), 70, 200), light, "80", Num(y + 40)));
        if (footer.Length > 0)
            f.Add(Text(s.Fonts.Regular, Write(files, dir, $"b{beat.Number}-f", footer), 30, "#FFFFFF@0.6", "80", "h-120"));
        return Still(s.Background, f, output, files);
    }

    /// <summary>A title card: intro (kicker + topic), a voice-only hook or close (its words), or the end card.</summary>
    public static FfmpegJob TitleCard(CardStyle s, string name, string kicker, string title, string? sub, bool scriptFont, string dir, string output)
    {
        var files = new List<TextFile>();
        var light = Light(s.Accent);
        var f = new List<string>(TopBar(s, dir, name, files));
        var (size, lines) = ComposeRules.FitHeadline(title, 5, [92, 80, 72, 64, 56]);
        var y = Math.Max(420, 760 - lines.Count * (int)(size * 1.2) / 2);
        if (kicker.Length > 0)
        {
            f.Add(Text(s.Fonts.Bold, Write(files, dir, name + "-k", kicker), 44, light, "80", Num(y - 110)));
            f.Add($"drawbox=x=80:y={y - 40}:w=120:h=8:color={Hex(light)}:t=fill");
        }
        if (scriptFont)
        {
            // Hindi or Kannada words usually come mixed with Latin names ("Claude Sonnet"). drawtext has one font per call
            // and the Devanagari/Kannada fonts have no Latin letters, so these lines go through libass, which falls back
            // to another font glyph by glyph (as the captions do). libass also wraps the line itself, by real glyph widths.
            var ass = $"[Script Info]\nScriptType: v4.00+\nPlayResX: {Width}\nPlayResY: {Height}\nWrapStyle: 0\n\n[V4+ Styles]\n"
                + "Format: Name, Fontname, Fontsize, PrimaryColour, SecondaryColour, OutlineColour, BackColour, Bold, Italic, Underline, StrikeOut, ScaleX, ScaleY, Spacing, Angle, BorderStyle, Outline, Shadow, Alignment, MarginL, MarginR, MarginV, Encoding\n"
                + $"Style: Card,Noto Sans,{Num((int)(size * 1.3))},&H00FFFFFF,&H00FFFFFF,&H00000000,&H00000000,-1,0,0,0,100,100,0,0,1,0,0,7,80,80,{Num(y)},1\n\n"
                + "[Events]\nFormat: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text\n"
                + $"Dialogue: 0,0:00:00.00,0:01:00.00,Card,,0,0,0,,{title.Replace("{", "(").Replace("}", ")")}\n";
            var assPath = Path.Combine(dir, name + "-title.ass").Replace('\\', '/');
            files.Add(new TextFile(assPath, ass));
            f.Add($"subtitles=filename={FilterPath(assPath)}");
            y += lines.Count * (int)(size * 1.2);
        }
        else
        {
            for (var i = 0; i < lines.Count; i++, y += (int)(size * 1.2))
                f.Add(Text(s.Fonts.Bold, Write(files, dir, $"{name}-t{i}", lines[i]), size, "#FFFFFF", "80", Num(y)));
        }
        if (sub is { Length: > 0 })
            f.Add(Text(s.Fonts.Regular, Write(files, dir, name + "-s", sub), 44, "#FFFFFF@0.8", "80", Num(y + 40)));
        return Still(s.Background, f, output, files);
    }

    /// <summary>
    /// The subscribe end screen: the background image (mark and SUBSCRIBE button) with the workspace's title, the line
    /// under it and up to two lines of handles, centred.
    /// </summary>
    public static FfmpegJob EndScreen(CardStyle s, string background, string title, string subtitle, IReadOnlyList<string> handles,
        string dir, string output)
    {
        var files = new List<TextFile>();
        var f = new List<string>
        {
            Text(s.Fonts.Bold, Write(files, dir, "end-title", title), 70, "#FFFFFF", "(w-tw)/2", "830"),
        };
        if (subtitle.Length > 0) f.Add(Text(s.Fonts.Regular, Write(files, dir, "end-sub", subtitle), 40, "#9EB3BD", "(w-tw)/2", "920"));
        for (var i = 0; i < Math.Min(2, handles.Count); i++)
            f.Add(Text(s.Fonts.Regular, Write(files, dir, $"end-h{i}", handles[i]), 42, "#FFFFFF", "(w-tw)/2", Num(1200 + i * 65)));
        return new FfmpegJob(["-y", "-loglevel", "error", "-i", background, "-vf", string.Join(",", f), "-frames:v", "1", output], files);
    }

    /// <summary>The top bar alone on a transparent canvas, laid over the face clips.</summary>
    public static FfmpegJob BarOverlay(CardStyle s, string dir, string output)
    {
        var files = new List<TextFile>();
        var f = TopBar(s, dir, "bar", files, opacity: "@0.92");
        return new FfmpegJob(
        [
            "-y", "-loglevel", "error", "-f", "lavfi", "-i", $"color=c=black@0.0:s={Width}x{Height},format=rgba",
            "-vf", string.Join(",", f), "-frames:v", "1", output,
        ], files);
    }

    /// <summary>
    /// ffmpeg starts one thread per CPU of the host, not of the container, for every input and for the encoder. On a
    /// large shared host that took the final encode past the server's 2 GB; two threads keep it well under 1 GB.
    /// </summary>
    public const string Threads = "2";

    /// <summary>The finished Short in one encode.</summary>
    public static FfmpegJob Final(ComposePlan p)
    {
        var args = new List<string> { "-y", "-loglevel", "error", "-filter_threads", Threads, "-filter_complex_threads", Threads };
        var filters = new List<string>();
        var input = 0;
        var segmentInputs = new List<int>();
        foreach (var seg in p.Video)
        {
            args.AddRange(["-threads", Threads]);
            if (seg.IsVideo) args.AddRange(["-i", seg.Path]);
            else args.AddRange(["-framerate", Num(Fps), "-loop", "1", "-t", F(seg.Duration), "-i", seg.Path]);
            segmentInputs.Add(input++);
        }
        var bar = input++;
        args.AddRange(["-threads", Threads, "-i", p.BarPng]);
        var voiceInputs = new List<int?>();
        foreach (var v in p.Voice)
        {
            if (v.Path is null) { voiceInputs.Add(null); continue; }
            args.AddRange(["-i", v.Path]);
            voiceInputs.Add(input++);
        }
        int? music = null;
        if (p.MusicPath is not null) { args.AddRange(["-stream_loop", "-1", "-i", p.MusicPath]); music = input++; }

        var total = Math.Round(p.Video.Sum(v => v.Duration), 3);
        var labels = new List<string>();
        for (var i = 0; i < p.Video.Count; i++)
        {
            var seg = p.Video[i];
            var k = segmentInputs[i];
            if (seg.IsVideo)
            {
                filters.Add($"[{k}:v]scale={Width}:{Height}:force_original_aspect_ratio=increase,crop={Width}:{Height},setsar=1,fps={Fps},"
                    + $"trim=duration={F(seg.Duration)},setpts=PTS-STARTPTS,tpad=stop_mode=clone:stop_duration={F(seg.Duration)},"
                    + $"trim=duration={F(seg.Duration)}[f{i}]");
                filters.Add($"[f{i}][{bar}:v]overlay=0:0,format=yuv420p[v{i}]");
            }
            else
            {
                filters.Add($"[{k}:v]scale={Width}:{Height},setsar=1,fps={Fps},format=yuv420p,trim=duration={F(seg.Duration)},setpts=PTS-STARTPTS[v{i}]");
            }
            labels.Add($"[v{i}]");
        }
        filters.Add($"{string.Concat(labels)}concat=n={labels.Count}:v=1:a=0[vc]");
        filters.Add($"[vc]subtitles=filename={FilterPath(p.AssPath)}[vout]");

        var audio = new List<string>();
        for (var i = 0; i < p.Voice.Count; i++)
        {
            var d = F(p.Voice[i].Duration);
            filters.Add(voiceInputs[i] is int a
                ? $"[{a}:a]aresample=44100,aformat=channel_layouts=stereo,apad,atrim=duration={d},asetpts=N/SR/TB[a{i}]"
                : $"anullsrc=r=44100:cl=stereo,atrim=duration={d}[a{i}]");
            audio.Add($"[a{i}]");
        }
        filters.Add($"{string.Concat(audio)}concat=n={audio.Count}:v=0:a=1,apad,atrim=duration={F(total)}[voice]");
        const string loud = "loudnorm=I=-14:TP=-1.5:LRA=11,aresample=44100";
        if (music is int m)
        {
            // The voice and the music are levelled separately, never the mix: music tracks are mastered far louder than
            // speech (-7 to -10 LUFS against about -20), and levelling the mix lifts the music in every pause. The bed
            // sits MusicDb below the voice and ducks a further ~6 dB while someone speaks (sidechain on the voice).
            filters.Add("[voice]asplit=2[vm][vk]");
            filters.Add($"[vm]{loud}[vn]");
            filters.Add($"[{m}:a]aresample=44100,aformat=channel_layouts=stereo,atrim=duration={F(total)},"
                + $"loudnorm=I={F(-14 + p.MusicDb)}:TP=-2:LRA=7,aresample=44100,"
                + $"afade=t=in:d=1,afade=t=out:st={F(Math.Max(0, total - 1.5))}:d=1.5[bedraw]");
            filters.Add("[bedraw][vk]sidechaincompress=threshold=0.03:ratio=6:attack=15:release=350[bed]");
            filters.Add("[vn][bed]amix=inputs=2:duration=first:normalize=0,alimiter=limit=0.9:level=disabled,aresample=44100[aout]");
        }
        else filters.Add($"[voice]{loud}[aout]");

        args.AddRange(["-filter_complex", string.Join(";", filters), "-map", "[vout]", "-map", "[aout]",
            "-c:v", "libx264", "-threads:v", Threads, "-preset", "veryfast", "-crf", "20", "-pix_fmt", "yuv420p", "-r", Num(Fps),
            "-c:a", "aac", "-b:a", "160k", "-ar", "44100", "-movflags", "+faststart", "-t", F(total), p.Output]);
        return new FfmpegJob(args, []);
    }

    private static List<string> TopBar(CardStyle s, string dir, string name, List<TextFile> files, string opacity = "")
    {
        return
        [
            // On the transparent canvas the box must replace the alpha too (replace=1), or it stays invisible over the face.
            $"drawbox=x=0:y=0:w=iw:h={BarHeight}:color={Hex(s.Accent)}{opacity}:t=fill" + (opacity.Length > 0 ? ":replace=1" : ""),
            Text(s.Fonts.Bold, Write(files, dir, name + "-ws", s.Workspace.ToUpperInvariant()), 40, "#FFFFFF", "48", $"({BarHeight}-th)/2"),
            // Over a face clip the bar is drawn on a transparent canvas, where a see-through colour washes out: solid white there.
            Text(s.Fonts.Regular, Write(files, dir, name + "-date", s.DateLine), 34, opacity.Length > 0 ? "#FFFFFF" : "#FFFFFF@0.85", "w-tw-48", $"({BarHeight}-th)/2"),
        ];
    }

    private static FfmpegJob Still(string background, List<string> filters, string output, List<TextFile> files) =>
        new([
            "-y", "-loglevel", "error", "-f", "lavfi", "-i", $"color=c={Hex(background)}:s={Width}x{Height}",
            "-vf", string.Join(",", filters), "-frames:v", "1", output,
        ], files);

    private static string Text(string font, string textFile, int size, string colour, string x, string y) =>
        $"drawtext=fontfile={FilterPath(font)}:textfile={FilterPath(textFile)}:fontsize={size}:fontcolor={Hex(colour)}:x={x}:y={y}";

    private static string Write(List<TextFile> files, string dir, string name, string text)
    {
        var path = Path.Combine(dir, name + ".txt").Replace('\\', '/');
        files.Add(new TextFile(path, text));
        return path;
    }

    /// <summary>"#0F766E" → "0x0F766E"; "#FFFFFF@0.6" keeps its opacity.</summary>
    public static string Hex(string colour)
    {
        var at = colour.IndexOf('@');
        var c = at < 0 ? colour : colour[..at];
        var alpha = at < 0 ? "" : colour[at..];
        return "0x" + (ComposeRules.NormaliseHex(c) ?? "#FFFFFF")[1..] + alpha;
    }

    /// <summary>The accent mixed 30% with white: readable on the dark cards, used for numbers and the caption highlight.</summary>
    public static string Light(string accent)
    {
        var h = ComposeRules.NormaliseHex(accent) ?? "#0F766E";
        int Mix(int i) => (int)Math.Round(Convert.ToInt32(h.Substring(i, 2), 16) * 0.7 + 255 * 0.3);
        return $"#{Mix(1):X2}{Mix(3):X2}{Mix(5):X2}";
    }

    /// <summary>Escapes a path for use as a filter option value.</summary>
    public static string FilterPath(string path) =>
        path.Replace('\\', '/').Replace(":", "\\:").Replace("'", "\\'").Replace(",", "\\,").Replace("[", "\\[").Replace("]", "\\]");

    public static string F(double v) => Math.Round(v, 3).ToString("0.###", CultureInfo.InvariantCulture);
    private static string Num(int v) => v.ToString(CultureInfo.InvariantCulture);
}
