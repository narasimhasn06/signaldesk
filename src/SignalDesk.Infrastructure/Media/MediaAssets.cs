using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SignalDesk.Infrastructure.Integrations;
using SignalDesk.Infrastructure.Persistence;

namespace SignalDesk.Infrastructure.Media;

public sealed class MediaAssetsOptions
{
    public const string Section = "MediaAssets";
    /// <summary>
    /// Day 10: the R2 folder (an unguessable name, e.g. assets-3f9c…) holding the base clips and music for the deployed
    /// server, which has no laptop folders. Empty = off (locally Docker mounts .local\base-clips and .local\music).
    /// </summary>
    public string Prefix { get; set; } = "";
}

public sealed record AssetPushResult(IReadOnlyList<string> Uploaded, long Bytes);

/// <summary>
/// Day 10: moves the recorded base clips and the music between the laptop and the deployed server through R2. The laptop
/// pushes the clips a workspace uses (and every .mp3) with a manifest; the server downloads them into its own folders on
/// start. R2 serves files by their public link, so the folder name is the only lock: keep MEDIA_ASSETS_PREFIX secret.
/// </summary>
public sealed class MediaAssets(IMediaStorage storage, IHttpClientFactory http, IOptions<MediaOptions> media, IOptions<MediaAssetsOptions> options,
    IOptions<R2Options> r2, SignalDeskDbContext db, ILogger<MediaAssets> log)
{
    public const string Manifest = "manifest.txt";
    private string Prefix => options.Value.Prefix.Trim().Trim('/');
    public bool IsConfigured => Prefix.Length >= 16 && storage.IsConfigured;

    public async Task<AssetPushResult> PushAsync(CancellationToken ct)
    {
        if (!IsConfigured) throw new ProviderException("Set MEDIA_ASSETS_PREFIX (at least 16 characters) and the R2 keys first.", 400);
        var wanted = (await db.BrandProfiles.AsNoTracking().Select(b => b.BaseClips).ToListAsync(ct))
            .SelectMany(x => x).Select(Path.GetFileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var files = new List<(string Key, string Path, string Type)>();
        if (Directory.Exists(media.Value.BaseClipsPath))
            foreach (var f in Directory.GetFiles(media.Value.BaseClipsPath, "*.mp4").Where(f => wanted.Contains(Path.GetFileName(f))))
                files.Add(($"base-clips/{Path.GetFileName(f)}", f, "video/mp4"));
        if (Directory.Exists(media.Value.MusicPath))
            foreach (var f in Directory.GetFiles(media.Value.MusicPath, "*.mp3"))
                files.Add(($"music/{Path.GetFileName(f)}", f, "audio/mpeg"));
        long bytes = 0;
        foreach (var (key, path, type) in files)
        {
            var content = await File.ReadAllBytesAsync(path, ct);
            await storage.PutAsync($"{Prefix}/{key}", content, type, ct);
            bytes += content.LongLength;
            log.LogInformation("Pushed {Key} ({Bytes:N0} bytes)", key, content.LongLength);
        }
        var manifest = string.Join("\n", files.Select(f => f.Key));
        await storage.PutAsync($"{Prefix}/{Manifest}", System.Text.Encoding.UTF8.GetBytes(manifest), "text/plain; charset=utf-8", ct);
        return new AssetPushResult([.. files.Select(f => f.Key)], bytes);
    }

    /// <summary>Downloads what the manifest lists into the media folders (skips files already there). Returns how many it fetched.</summary>
    public async Task<int> PullAsync(CancellationToken ct)
    {
        if (!IsConfigured) return 0;
        var client = http.CreateClient(R2Storage.HttpClientName);
        var baseUrl = $"{r2.Value.PublicBaseUrl.TrimEnd('/')}/{Prefix}";
        var lines = (await client.GetStringAsync($"{baseUrl}/{Manifest}", ct))
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var fetched = 0;
        foreach (var key in lines)
        {
            var name = Path.GetFileName(key);
            var folder = key.StartsWith("base-clips/", StringComparison.Ordinal) ? media.Value.BaseClipsPath
                : key.StartsWith("music/", StringComparison.Ordinal) ? media.Value.MusicPath : null;
            if (folder is null || name.Length == 0) continue;
            Directory.CreateDirectory(folder);
            var target = Path.Combine(folder, name);
            if (File.Exists(target)) continue;
            var temp = target + ".part";
            var url = $"{baseUrl}/{string.Join('/', key.Split('/').Select(Uri.EscapeDataString))}";
            using (var res = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                res.EnsureSuccessStatusCode();
                await using var file = File.Create(temp);
                await res.Content.CopyToAsync(file, ct);
            }
            File.Move(temp, target, overwrite: true);
            fetched++;
            log.LogInformation("Fetched {Key} from R2", key);
        }
        return fetched;
    }
}
