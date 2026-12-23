using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SignalDesk.Core.Domain;
using SignalDesk.Core.Media;
using SignalDesk.Infrastructure.Content;
using SignalDesk.Infrastructure.Persistence;

namespace SignalDesk.Infrastructure.Media;

/// <summary>
/// Day 9: makes a finished Short's thumbnail in the channel's format (face, label, three-line headline, pill, mark) and
/// stores it in R2 next to the Short as thumbnail.jpg. The composer calls it for every Short; the Studio's "Apply
/// thumbnail and playlist" calls it again so an older Short gets the new design.
/// </summary>
public sealed class ThumbnailService(SignalDeskDbContext db, ContentWriter writer, IMediaStorage storage, IVideoTools video,
    IOptions<MediaOptions> media, ILogger<ThumbnailService> log)
{
    public static string Key(Composition c) => $"final/{c.PackId:N}/{c.Id:N}/thumbnail.jpg";

    /// <summary>The R2 key of the composition's current thumbnail (the Day 7 title card was a PNG).</summary>
    public static string CurrentKey(Composition c) =>
        c.ThumbnailUrl?.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) == true ? Key(c) : $"final/{c.PackId:N}/{c.Id:N}/thumbnail.png";

    /// <summary>Makes and stores the thumbnail; sets ThumbnailUrl (the caller saves). Returns what wrote the words.</summary>
    public async Task<string> MakeAsync(Composition c, CancellationToken ct)
    {
        var dir = Path.Combine(Path.GetTempPath(), "signaldesk-thumb", c.Id.ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var render = await db.Renders.AsNoTracking().Include(r => r.Assets).SingleAsync(r => r.Id == c.RenderId, ct);
            var profile = await db.BrandProfiles.AsNoTracking().SingleAsync(b => b.WorkspaceId == c.WorkspaceId, ct);
            var drafts = await db.Drafts.AsNoTracking().Where(d => d.PackId == c.PackId).ToListAsync(ct);
            var youtube = drafts.Where(d => d.Channel == ContentChannel.YouTube).OrderByDescending(d => d.Version).FirstOrDefault();
            var script = drafts.FirstOrDefault(d => d.Channel == ContentChannel.Script && d.Version == c.DraftVersion)
                ?? drafts.Where(d => d.Channel == ContentChannel.Script).OrderByDescending(d => d.Version).FirstOrDefault();
            var title = youtube?.Title is { Length: > 0 } t ? t
                : await db.ContentPacks.Where(p => p.Id == c.PackId).Join(db.Topics, p => p.TopicId, x => x.Id, (p, x) => x.Title).FirstAsync(ct);
            var language = profile.ShortLanguage is "hi" or "kn" ? profile.ShortLanguage : "en";
            var (text, by) = await writer.ThumbnailTextAsync(title, script?.Body ?? "", language, ct);

            var faceAsset = render.Assets.FirstOrDefault(a => a.Part == "hook" && a.Kind == "face")
                ?? render.Assets.FirstOrDefault(a => a.Kind == "face");
            string? face = null;
            if (faceAsset is not null)
            {
                face = Path.Combine(dir, "face.mp4").Replace('\\', '/');
                await File.WriteAllBytesAsync(face, await storage.GetAsync(faceAsset.Key, ct), ct);
            }
            var m = media.Value;
            var fonts = language switch
            {
                "hi" => new ThumbnailFonts(m.FontHindiBold, m.FontHindiBold, "Noto Sans Devanagari", "Noto Sans Devanagari", "Noto Sans Devanagari"),
                "kn" => new ThumbnailFonts(m.FontKannadaBold, m.FontKannadaBold, "Noto Sans Kannada", "Noto Sans Kannada", "Noto Sans Kannada"),
                _ => new ThumbnailFonts(m.FontThumbBlack, m.FontThumbBold, "Lato Black", "Lato", "Lato Heavy"),
            };
            var output = Path.Combine(dir, "thumbnail.jpg").Replace('\\', '/');
            var job = ThumbnailCommands.Build(new ThumbnailSpec(text, face, 0.3, ComposeRules.NormaliseHex(profile.AccentColor) ?? "#0F766E",
                m.IconPath, fonts, dir.Replace('\\', '/'), output));
            foreach (var f in job.Files) await File.WriteAllTextAsync(f.Path, f.Text, ct);
            await video.RunFfmpegAsync(job.Args, ct);
            c.ThumbnailUrl = await storage.PutAsync(Key(c), await File.ReadAllBytesAsync(output, ct), "image/jpeg", ct);
            log.LogInformation("Thumbnail for composition {CompositionId}: {Text} ({By})", c.Id, text, by);
            return by;
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
