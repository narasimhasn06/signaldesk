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
}

/// <summary>The two video operations the studio needs. ffmpeg in the app, a fake in tests.</summary>
public interface IVideoTools
{
    Task<double> DurationAsync(string path, CancellationToken ct);
    /// <summary>Cuts [start, start+length) out of a clip, without sound, as an H.264 mp4 at the clip's own size.</summary>
    Task TrimAsync(string source, double start, double length, string target, CancellationToken ct);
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

    public Task TrimAsync(string source, double start, double length, string target, CancellationToken ct) =>
        RunAsync(options.Value.FfmpegPath,
        [
            "-y", "-loglevel", "error", "-ss", F(start), "-i", source, "-t", F(length), "-an",
            "-c:v", "libx264", "-preset", "veryfast", "-crf", "20", "-pix_fmt", "yuv420p", "-movflags", "+faststart", target,
        ], ct);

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
                throw new ProviderException($"{Path.GetFileName(exe)} failed: {(err.Length > 300 ? err[..300] : err)}".Trim(), 500);
            }
            return await stdout;
        }
    }
}
