using System.Diagnostics;
using System.Globalization;
using Microsoft.Extensions.Options;

namespace SignalDesk.Infrastructure.Media;

public sealed class MediaOptions
{
    public const string Section = "Media";
    /// <summary>The recorded base clips. Docker mounts .local\base-clips here read-only.</summary>
    public string BaseClipsPath { get; set; } = "/data/base-clips";
    /// <summary>Tests switch the background worker off and process renders on request.</summary>
    public bool WorkerEnabled { get; set; } = true;
    /// <summary>The longest a lip-sync job may run before the render fails.</summary>
    public int MaxLipsyncMinutes { get; set; } = 20;
    public string FfmpegPath { get; set; } = "ffmpeg";
    public string FfprobePath { get; set; } = "ffprobe";

    // Day 7: the composer.
    /// <summary>Royalty-free music for the bed under the voice (.mp3). Docker mounts .local\music here; empty = no music.</summary>
    public string MusicPath { get; set; } = "/data/music";
    /// <summary>How far the music bed sits under the voice, in LU (both are levelled first; the bed also ducks under speech).</summary>
    public double MusicDb { get; set; } = -15;
    public string FontBold { get; set; } = "/usr/share/fonts/truetype/noto/NotoSans-Bold.ttf";
    public string FontRegular { get; set; } = "/usr/share/fonts/truetype/noto/NotoSans-Regular.ttf";
    public string FontHindiBold { get; set; } = "/usr/share/fonts/truetype/noto/NotoSansDevanagari-Bold.ttf";
    public string FontKannadaBold { get; set; } = "/usr/share/fonts/truetype/noto/NotoSansKannada-Bold.ttf";
    // Day 9: the thumbnail (the channel's format: Lato for Latin text, Noto for Hindi and Kannada).
    public string FontThumbBlack { get; set; } = "/usr/share/fonts/truetype/lato/Lato-Black.ttf";
    public string FontThumbBold { get; set; } = "/usr/share/fonts/truetype/lato/Lato-Bold.ttf";
    /// <summary>The SignalDesk mark (white arcs, yellow dot) on a transparent background.</summary>
    public string IconPath { get; set; } = "/app/assets/brand/icon.png";
    /// <summary>The subscribe end screen's background (mark and SUBSCRIBE button), copied into the image from assets/brand.</summary>
    public string EndScreenPath { get; set; } = "/app/assets/brand/end-screen.png";
}

public sealed record VideoInfo(double Seconds, int Width, int Height);

/// <summary>The two video operations the studio needs. ffmpeg in the app, a fake in tests.</summary>
public interface IVideoTools
{
    Task<double> DurationAsync(string path, CancellationToken ct);
    /// <summary>Day 13: length and picture size (as shown, so a phone's rotated video counts as upright) of a file or web address.</summary>
    Task<VideoInfo> ProbeAsync(string pathOrUrl, CancellationToken ct);
    /// <summary>Cuts [start, start+length) out of a clip, without sound, as an H.264 mp4 at the clip's own size.</summary>
    Task TrimAsync(string source, double start, double length, string target, CancellationToken ct);
    /// <summary>Day 7: runs ffmpeg with these arguments (the composer's cards and final encode).</summary>
    Task RunFfmpegAsync(IReadOnlyList<string> args, CancellationToken ct);
}

public sealed class FfmpegVideoTools(IOptions<MediaOptions> options) : IVideoTools
{
    public async Task<double> DurationAsync(string path, CancellationToken ct)
    {
        var output = await RunAsync(options.Value.FfprobePath,
            ["-v", "error", "-show_entries", "format=duration", "-of", "default=noprint_wrappers=1:nokey=1", path], ct);
        return double.TryParse(output.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d)
            ? d : throw new ProviderException($"ffprobe could not read the length of {Path.GetFileName(path)}.", 400);
    }

    public async Task<VideoInfo> ProbeAsync(string pathOrUrl, CancellationToken ct) => ReadProbe(await RunAsync(options.Value.FfprobePath,
        ["-v", "error", "-select_streams", "v:0", "-show_entries", "format=duration:stream=width,height:stream_side_data=rotation", "-of", "json", pathOrUrl], ct))
        ?? throw new ProviderException("The file could not be read as a video.", 400);

    public static VideoInfo? ReadProbe(string json)
    {
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (!root.TryGetProperty("streams", out var streams) || streams.GetArrayLength() == 0 || !root.TryGetProperty("format", out var format)
            || !format.TryGetProperty("duration", out var d) || !double.TryParse(d.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds)) return null;
        var v = streams[0];
        if (!v.TryGetProperty("width", out var w) || !v.TryGetProperty("height", out var h)) return null;
        var turn = v.TryGetProperty("side_data_list", out var side)
            ? side.EnumerateArray().Select(x => x.TryGetProperty("rotation", out var r) ? r.GetDouble() : 0).FirstOrDefault(x => x != 0) : 0;
        return Math.Abs(turn % 180) == 90 ? new(seconds, h.GetInt32(), w.GetInt32()) : new(seconds, w.GetInt32(), h.GetInt32());
    }

    public Task TrimAsync(string source, double start, double length, string target, CancellationToken ct) =>
        RunAsync(options.Value.FfmpegPath,
        [
            "-y", "-loglevel", "error", "-threads", ComposeCommands.Threads, "-ss", F(start), "-i", source, "-t", F(length), "-an",
            "-c:v", "libx264", "-threads:v", ComposeCommands.Threads, "-preset", "veryfast", "-crf", "20", "-pix_fmt", "yuv420p", "-movflags", "+faststart", target,
        ], ct);

    public Task RunFfmpegAsync(IReadOnlyList<string> args, CancellationToken ct) => RunAsync(options.Value.FfmpegPath, args, ct);

    private static string F(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);

    private static async Task<string> RunAsync(string exe, IReadOnlyList<string> args, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(exe) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var a in args) psi.ArgumentList.Add(a);
        Process process;
        try { process = Process.Start(psi) ?? throw new ProviderException($"{exe} did not start.", 500); }
        catch (System.ComponentModel.Win32Exception) { throw new ProviderException($"{exe} is not installed in the API container.", 500); }
        using (process)
        {
            var stdout = process.StandardOutput.ReadToEndAsync(ct);
            var stderr = process.StandardError.ReadToEndAsync(ct);
            await process.WaitForExitAsync(ct);
            if (process.ExitCode != 0)
            {
                var err = await stderr;
                throw new ProviderException($"{Path.GetFileName(exe)} failed: {(err.Length > 400 ? err[^400..] : err)}".Trim(), 400);
            }
            return await stdout;
        }
    }
}
