using System.Globalization;
using System.Text;
using SignalDesk.Core.Media;

namespace SignalDesk.Infrastructure.Media;

/// <summary>Fonts for the thumbnail: the headline's heavy face, the pills' bold face, and the ASS family names for libass.</summary>
public sealed record ThumbnailFonts(string BlackPath, string BoldPath, string BlackFamily, string BoldFamily, string PillFamily);

/// <summary>
/// Everything one thumbnail needs. Face: a lip-synced clip (or null for voice-only workspaces); FaceAt: the second to take
/// the frame from. Accent: the teal pill's colour. Icon: the SignalDesk mark (transparent PNG).
/// </summary>
public sealed record ThumbnailSpec(ThumbnailText Text, string? Face, double FaceAt, string Accent, string Icon, ThumbnailFonts Fonts,
    string Dir, string Output);

/// <summary>
/// Day 9: the Short's thumbnail in the channel's format (1080×1920 JPEG): the presenter's face, darkened at the top and the
/// bottom; a yellow label pill; a three-line headline with the middle line large and yellow; a teal pill; the mark. All text
/// goes through libass (so Hindi and Kannada are shaped properly); the pills are ASS drawings sized from the font's widths.
/// </summary>
public static class ThumbnailCommands
{
    public const int W = 1080;
    public const int H = 1920;
    public const string Yellow = "#FBBF24";
    private const int LabelY = 355, LabelH = 68, LabelSize = 44;
    private const int TopY = 482, HighY = 615, BottomY = 745;
    private const int LineSize = 104, HighSize = 150, MaxTextWidth = 960;
    private const int PillY = 1505, PillH = 130, PillW = 900, PillSize = 56;
    private const int IconY = 1652, IconW = 96;

    public static FfmpegJob Build(ThumbnailSpec s)
    {
        var assPath = Path.Combine(s.Dir, "thumbnail.ass").Replace('\\', '/');
        var inputs = new List<string> { "-y", "-loglevel", "error" };
        if (s.Face is not null) inputs.AddRange(["-ss", ComposeCommands.F(s.FaceAt), "-i", s.Face]);
        else inputs.AddRange(["-f", "lavfi", "-i", $"color=c=0x0B1220:s={W}x{H}"]);
        inputs.AddRange(["-i", s.Icon]);
        // Top: near-black over the wall, fading out above the face. Bottom: deep navy under the teal pill.
        var top = Fade("0x1C1E21", "255*min(1\\,max(0\\,(900-Y)/430))");
        var bottom = Fade("0x0A1626", "240*min(1\\,max(0\\,(Y-1330)/470))");
        var graph = $"[0:v]scale={W}:{H}:force_original_aspect_ratio=increase,crop={W}:{H},setsar=1,format=rgba[bg];"
            + $"{top}[top];{bottom}[bot];[bg][top]overlay=format=auto[a];[a][bot]overlay=format=auto[b];"
            + $"[b]subtitles=filename={ComposeCommands.FilterPath(assPath)}[c];"
            + $"[1:v]scale={IconW}:-1[icon];[c][icon]overlay=x=(W-w)/2:y={IconY},format=yuvj420p[out]";
        return new([.. inputs, "-filter_complex", graph, "-map", "[out]", "-frames:v", "1", "-q:v", "3", s.Output],
            [new TextFile(assPath, Ass(s))]);
    }

    private static string Fade(string colour, string alpha) =>
        $"color=c={colour}:s={W}x{H}:d=1,format=rgba,geq=r='r(X,Y)':g='g(X,Y)':b='b(X,Y)':a='{alpha}'";

    /// <summary>The ASS script: two pill drawings, then the five lines of text, all centred.</summary>
    public static string Ass(ThumbnailSpec s)
    {
        var t = s.Text;
        var f = s.Fonts;
        var sb = new StringBuilder();
        sb.Append($"[Script Info]\nScriptType: v4.00+\nPlayResX: {W}\nPlayResY: {H}\nWrapStyle: 2\nScaledBorderAndShadow: yes\n\n[V4+ Styles]\n");
        sb.Append("Format: Name, Fontname, Fontsize, PrimaryColour, SecondaryColour, OutlineColour, BackColour, Bold, Italic, Underline, StrikeOut, ScaleX, ScaleY, Spacing, Angle, BorderStyle, Outline, Shadow, Alignment, MarginL, MarginR, MarginV, Encoding\n");
        sb.Append($"Style: Shape,{f.BoldFamily},20,&H00FFFFFF,&H00FFFFFF,&H00000000,&H00000000,0,0,0,0,100,100,0,0,1,0,0,7,0,0,0,1\n");
        sb.Append($"Style: Label,{f.BoldFamily},{LabelSize},&H00111111,&H00111111,&H00000000,&H00000000,-1,0,0,0,100,100,0,0,1,0,0,5,0,0,0,1\n");
        sb.Append($"Style: Line,{f.BlackFamily},{LineSize},&H00FFFFFF,&H00FFFFFF,&H00000000,&H00000000,-1,0,0,0,100,100,0,0,1,0,0,5,0,0,0,1\n");
        sb.Append($"Style: High,{f.BlackFamily},{HighSize},{Bgr(Yellow)},{Bgr(Yellow)},&H00000000,&H00000000,-1,0,0,0,100,100,0,0,1,0,0,5,0,0,0,1\n");
        sb.Append($"Style: Pill,{f.PillFamily},{PillSize},&H00FFFFFF,&H00FFFFFF,&H00000000,&H00000000,-1,0,0,0,100,100,0,0,1,0,0,5,0,0,0,1\n\n");
        sb.Append("[Events]\nFormat: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text\n");

        if (t.Label.Length > 0)
        {
            var width = Math.Min(MaxTextWidth, FontMetrics.Measure(f.BoldPath, t.Label, LabelSize) + 70);
            Event(sb, 0, "Shape", $"{{\\pos({N(W / 2.0 - width / 2)},{N(LabelY - LabelH / 2.0)})\\1c{Bgr(Yellow)}\\p1}}{PillPath(width, LabelH)}{{\\p0}}");
            Event(sb, 1, "Label", $"{{\\pos({W / 2},{LabelY})\\fsp1}}{Safe(t.Label)}");
        }
        Line(sb, "Line", t.Top, TopY, LineSize, f.BlackPath);
        Line(sb, "High", t.Highlight, HighY, HighSize, f.BlackPath);
        Line(sb, "Line", t.Bottom, BottomY, LineSize, f.BlackPath);
        if (t.Pill.Length > 0)
        {
            Event(sb, 0, "Shape", $"{{\\pos({(W - PillW) / 2},{PillY - PillH / 2})\\1c{Bgr(s.Accent)}\\1a&H10&\\p1}}{PillPath(PillW, PillH)}{{\\p0}}");
            var size = Fit(t.Pill, PillSize, PillW - 80, f.BoldPath);
            Event(sb, 1, "Pill", $"{{\\pos({W / 2},{PillY})\\fs{size}}}{Safe(t.Pill)}");
        }
        return sb.ToString();
    }

    private static void Line(StringBuilder sb, string style, string text, int y, int size, string font)
    {
        if (text.Length == 0) return;
        Event(sb, 1, style, $"{{\\pos({W / 2},{y})\\fs{Fit(text, size, MaxTextWidth, font)}}}{Safe(text)}");
    }

    /// <summary>The largest size up to <paramref name="size"/> at which the text fits the width.</summary>
    public static int Fit(string text, int size, double maxWidth, string font)
    {
        var width = FontMetrics.Measure(font, text, size);
        return width <= maxWidth ? size : Math.Max(36, (int)(size * maxWidth / width));
    }

    private static void Event(StringBuilder sb, int layer, string style, string text) =>
        sb.Append($"Dialogue: {layer},0:00:00.00,0:00:05.00,{style},,0,0,0,,{text}\n");

    /// <summary>A pill (rounded ends) as an ASS drawing with its top-left at the \pos point.</summary>
    public static string PillPath(double w, double h)
    {
        var r = h / 2;
        var k = r * 0.5523;
        return $"m {N(r)} 0 l {N(w - r)} 0 b {N(w - r + k)} 0 {N(w)} {N(r - k)} {N(w)} {N(r)} b {N(w)} {N(r + k)} {N(w - r + k)} {N(h)} {N(w - r)} {N(h)} "
            + $"l {N(r)} {N(h)} b {N(r - k)} {N(h)} 0 {N(r + k)} 0 {N(r)} b 0 {N(r - k)} {N(r - k)} 0 {N(r)} 0";
    }

    /// <summary>"#FBBF24" → "&amp;H0024BFFB" (ASS colours are BGR).</summary>
    public static string Bgr(string hex)
    {
        var h = ComposeRules.NormaliseHex(hex) ?? "#FFFFFF";
        return $"&H00{h[5..7]}{h[3..5]}{h[1..3]}";
    }

    private static string Safe(string text) => text.Replace("{", "(").Replace("}", ")").Replace("\\", "/").Replace("\n", " ");

    private static string N(double v) => Math.Round(v, 1).ToString("0.#", CultureInfo.InvariantCulture);
}
