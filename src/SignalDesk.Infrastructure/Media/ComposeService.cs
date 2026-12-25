using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SignalDesk.Core.Domain;
using SignalDesk.Core.Media;
using SignalDesk.Infrastructure.Activity;
using SignalDesk.Infrastructure.Content;
using SignalDesk.Infrastructure.Persistence;
using SignalDesk.Infrastructure.Telegram;

namespace SignalDesk.Infrastructure.Media;

public sealed record ComposeResult(bool Ok, string Message, Composition? Composition = null);

/// <summary>
/// Day 7: turns a ready render into the finished Short. Downloads the render's files from R2, draws the cards,
/// writes the captions, and runs one ffmpeg encode: intro card, hook (face clip with the top bar, or a card), one
/// headline card per body beat, close, end card; captions burned in; music under the voice; loudness at -14 LUFS.
/// The result goes to R2 as final/{pack}/{composition}/short.mp4 with a thumbnail. No ElevenLabs calls.
/// </summary>
public sealed class ComposeService(SignalDeskDbContext db, IMediaStorage storage, IVideoTools video, ContentPackService packs, ThumbnailService thumbnails,
    TelegramClient telegram, IActivityLogger activity, IOptions<MediaOptions> media, IOptions<ContentOptions> content,
    TimeProvider clock, ILogger<ComposeService> log, Echo.WorkLog work)
{
    public const double IntroSeconds = 1.5;
    public const double EndSeconds = 3.0;
    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    /// <summary>Queues a new composition of the pack's latest ready render (or returns the one under way).</summary>
    public async Task<ComposeResult> QueueAsync(ContentPack pack, string actor, string? requestId, CancellationToken ct)
    {
        var running = await db.Compositions.FirstOrDefaultAsync(c => c.PackId == pack.Id
            && (c.Status == RenderStatus.Queued || c.Status == RenderStatus.Rendering), ct);
        if (running is not null) return new(true, "The Short is already being put together.", running);
        var render = await db.Renders.AsNoTracking().Where(r => r.PackId == pack.Id && r.Status == RenderStatus.Ready)
            .OrderByDescending(r => r.FinishedAt).FirstOrDefaultAsync(ct);
        if (render is null) return new(false, "Render the voice first: there is no ready render of this pack.");
        if (!storage.IsConfigured) return new(false, "Cloudflare R2 is not set up in .env (R2_*).");
        var script = ContentPackService.Current(pack, ContentChannel.Script);
        var c = new Composition
        {
            WorkspaceId = pack.WorkspaceId, PackId = pack.Id, RenderId = render.Id, DraftVersion = script?.Version ?? render.DraftVersion,
            CreatedAt = Now, CreatedBy = actor, Step = "queued",
        };
        db.Compositions.Add(c);
        await db.SaveChangesAsync(ct);
        var note = script is not null && script.Version != render.DraftVersion
            ? $" The voice is from script v{render.DraftVersion}; the cards use v{script.Version}. Render again for new words."
            : "";
        return new(true, "Queued: the Short is put together in about a minute." + note, c);
    }

    /// <summary>
    /// Shorts cut off by a restart are marked failed, not started again: if the encode itself took the server down,
    /// starting it again on every start would keep the whole site down. Composing again is free.
    /// </summary>
    public async Task<int> FailInterruptedAsync(CancellationToken ct)
    {
        var stuck = await db.Compositions.Where(c => c.Status == RenderStatus.Rendering).ToListAsync(ct);
        foreach (var c in stuck)
        {
            c.Status = RenderStatus.Failed;
            c.Error = "The server restarted while this Short was being put together. Compose it again (no credits used).";
            c.FinishedAt = Now;
        }
        await db.SaveChangesAsync(ct);
        return stuck.Count;
    }

    public async Task<Composition?> ProcessNextAsync(CancellationToken ct)
    {
        var c = await db.Compositions.Where(x => x.Status == RenderStatus.Queued).OrderBy(x => x.CreatedAt).FirstOrDefaultAsync(ct);
        if (c is null) return null;
        var title = await db.ContentPacks.Where(p => p.Id == c.PackId).Join(db.Topics, p => p.TopicId, t => t.Id, (p, t) => t.Title).FirstOrDefaultAsync(ct) ?? "";
        await work.RunAsync(c.WorkspaceId, WorkTasks.Video, title, c.PackId, () => ProcessAsync(c, ct));
        return c;
    }

    private async Task ProcessAsync(Composition c, CancellationToken ct)
    {
        var dir = Path.Combine(Path.GetTempPath(), "signaldesk-compose", c.Id.ToString("N"));
        string[] command = [];
        try
        {
            c.Status = RenderStatus.Rendering;
            c.StartedAt = Now;
            c.Error = null;
            await StepAsync(c, "downloading the render", ct);
            Directory.CreateDirectory(dir);

            var render = await db.Renders.AsNoTracking().Include(r => r.Assets).SingleAsync(r => r.Id == c.RenderId, ct);
            var pack = await packs.FindAsync(c.PackId, ct) ?? throw new ProviderException("The pack no longer exists.", 400);
            var topic = await db.Topics.AsNoTracking().SingleAsync(t => t.Id == pack.TopicId, ct);
            var workspace = await db.Workspaces.AsNoTracking().SingleAsync(w => w.Id == c.WorkspaceId, ct);
            var profile = await db.BrandProfiles.AsNoTracking().SingleAsync(b => b.WorkspaceId == c.WorkspaceId, ct);
            var spokenDraft = await db.Drafts.AsNoTracking().SingleAsync(d => d.Id == render.DraftId, ct);
            var cardDraft = pack.Drafts.FirstOrDefault(d => d.Channel == ContentChannel.Script && d.Version == c.DraftVersion) ?? spokenDraft;
            var language = profile.ShortLanguage is "hi" or "kn" ? profile.ShortLanguage : "en";
            var rules = language == "en" ? MediaRules.ParsePronunciations(profile.Pronunciations) : new List<Pronunciation>();
            var written = MediaRules.Split(spokenDraft.Body);

            // The render's files, per part.
            var parts = new Dictionary<string, PartFiles>();
            foreach (var name in new[] { "hook", "body", "close" })
            {
                var voice = render.Assets.FirstOrDefault(a => a.Part == name && a.Kind == "voice");
                if (voice is null) continue;
                var timing = render.Assets.FirstOrDefault(a => a.Part == name && a.Kind == "timing");
                var face = render.Assets.FirstOrDefault(a => a.Part == name && a.Kind == "face");
                var text = render.Assets.FirstOrDefault(a => a.Part == name && a.Kind == "text");
                var voicePath = await DownloadAsync(voice.Key, dir, $"{name}.mp3", ct);
                var facePath = face is null ? null : await DownloadAsync(face.Key, dir, $"{name}-face.mp4", ct);
                var alignment = timing is null ? "" : Encoding.UTF8.GetString(await storage.GetAsync(timing.Key, ct));
                var display = text is not null
                    ? Encoding.UTF8.GetString(await storage.GetAsync(text.Key, ct))
                    : name switch { "hook" => written.Hook, "body" => written.Body, _ => written.Close };
                var words = ComposeRules.TimeWords(display, ComposeRules.SpokenWords(alignment), rules, voice.DurationSeconds);
                parts[name] = new PartFiles(voicePath, voice.DurationSeconds, facePath, face?.DurationSeconds ?? 0, display, words);
            }
            if (!parts.ContainsKey("hook")) throw new ProviderException("The render has no hook audio.", 400);

            // Cards.
            await StepAsync(c, "drawing the cards", ct);
            var accent = ComposeRules.NormaliseHex(profile.AccentColor) ?? "#0F766E";
            var tz = Zone(workspace.Timezone);
            var today = TimeZoneInfo.ConvertTimeFromUtc(Now, tz);
            var fonts = new FontSet(media.Value.FontBold, media.Value.FontRegular,
                language switch { "hi" => media.Value.FontHindiBold, "kn" => media.Value.FontKannadaBold, _ => media.Value.FontBold });
            var style = new CardStyle(accent, workspace.Name, "AI news · " + today.ToString("d MMM yyyy", CultureInfo.InvariantCulture), fonts);
            var sources = (await packs.SourcesAsync(topic, ct)).Select(s => s.SourceName).Distinct(StringComparer.OrdinalIgnoreCase).Take(3).ToList();
            var footer = sources.Count > 0 ? "Sources: " + string.Join(" · ", sources) : "";
            var scriptFont = language != "en";

            var timeline = new List<Segment>();
            var voiceTrack = new List<VoicePart>();
            var captions = new List<CaptionChunk>();
            var offset = 0.0;

            var intro = await CardAsync(ComposeCommands.TitleCard(style, "intro", "AI NEWS · " + today.ToString("d MMM", CultureInfo.InvariantCulture).ToUpperInvariant(),
                topic.Title, null, false, dir, Png(dir, "intro")), ct);
            timeline.Add(new Segment(false, intro, IntroSeconds));
            voiceTrack.Add(new VoicePart(null, IntroSeconds));
            offset += IntroSeconds;

            async Task FaceOrCardAsync(string name)
            {
                if (!parts.TryGetValue(name, out var p)) return;
                var length = p.FacePath is not null ? Math.Max(p.FaceSeconds, p.VoiceSeconds + 0.15) : p.VoiceSeconds + 0.4;
                length = Math.Round(length, 3);
                var path = p.FacePath ?? await CardAsync(ComposeCommands.TitleCard(style, name, "", p.Display, null, scriptFont, dir, Png(dir, name)), ct);
                timeline.Add(new Segment(p.FacePath is not null, path, length));
                voiceTrack.Add(new VoicePart(p.VoicePath, length));
                captions.AddRange(Shift(ComposeRules.Chunks(p.Words), offset));
                offset += length;
            }

            await FaceOrCardAsync("hook");
            if (parts.TryGetValue("body", out var body))
            {
                var bodyLength = Math.Round(body.VoiceSeconds + 0.3, 3);
                var beats = ComposeRules.Beats(body.Display, body.Words, cardDraft.Lines, bodyLength);
                foreach (var beat in beats)
                {
                    var png = await CardAsync(ComposeCommands.BeatCard(style, beat, beats.Count, footer, dir, Png(dir, $"beat{beat.Number}")), ct);
                    timeline.Add(new Segment(false, png, Math.Round(beat.End - beat.Start, 3)));
                }
                voiceTrack.Add(new VoicePart(body.VoicePath, Math.Round(beats.Sum(b => b.End - b.Start), 3)));
                captions.AddRange(Shift(ComposeRules.Chunks(body.Words), offset));
                offset += beats.Sum(b => b.End - b.Start);
            }
            await FaceOrCardAsync("close");

            var handles = new List<string>();
            if (profile.YouTubeHandle.Length > 0) handles.Add("YouTube  " + profile.YouTubeHandle);
            if (profile.InstagramHandle.Length > 0) handles.Add("Instagram  " + profile.InstagramHandle);
            if (handles.Count == 0) handles.Add($"Follow {workspace.Name} · sources in the description");
            var end = File.Exists(media.Value.EndScreenPath)
                ? await CardAsync(ComposeCommands.EndScreen(style, media.Value.EndScreenPath,
                    profile.EndTitle.Length > 0 ? profile.EndTitle : "Daily AI news", profile.EndSubtitle, handles, dir, Png(dir, "end")), ct)
                : await CardAsync(ComposeCommands.TitleCard(style, "end", "", "Sources in the description",
                    $"Follow {workspace.Name} for daily AI news", false, dir, Png(dir, "end")), ct);
            timeline.Add(new Segment(false, end, EndSeconds));
            voiceTrack.Add(new VoicePart(null, EndSeconds));
            var bar = await CardAsync(ComposeCommands.BarOverlay(style, dir, Png(dir, "bar")), ct);

            // Captions and music.
            var captionFont = language switch { "hi" => "Noto Sans Devanagari", "kn" => "Noto Sans Kannada", _ => "Noto Sans" };
            var assPath = Path.Combine(dir, "captions.ass").Replace('\\', '/');
            await File.WriteAllTextAsync(assPath, ComposeRules.Ass(captions, captionFont, ComposeCommands.Light(accent)), ct);
            var music = PickMusic(c.PackId);

            await StepAsync(c, "encoding the Short", ct);
            var output = Path.Combine(dir, "short.mp4").Replace('\\', '/');
            var job = ComposeCommands.Final(new ComposePlan(timeline, voiceTrack, bar, assPath, music, output, media.Value.MusicDb));
            command = [.. job.Args];
            var watch = Stopwatch.StartNew();
            await video.RunFfmpegAsync(job.Args, ct);
            watch.Stop();

            await StepAsync(c, "uploading", ct);
            var bytes = await File.ReadAllBytesAsync(output, ct);
            c.Key = $"final/{c.PackId:N}/{c.Id:N}/short.mp4";
            c.Url = await storage.PutAsync(c.Key, bytes, "video/mp4", ct);
            c.ThumbnailUrl = await storage.PutAsync($"final/{c.PackId:N}/{c.Id:N}/thumbnail.png", await File.ReadAllBytesAsync(intro, ct), "image/png", ct);
            // Day 9: the thumbnail in the channel's format (face + headline); the title card above stays as the fallback.
            await StepAsync(c, "making the thumbnail", ct);
            try { await thumbnails.MakeAsync(c, ct); }
            catch (Exception ex) when (ex is ProviderException or HttpRequestException or IOException or InvalidOperationException && !ct.IsCancellationRequested)
            {
                log.LogWarning("Thumbnail for composition {CompositionId} failed, keeping the title card: {Message}", c.Id, ex.Message);
            }
            c.Bytes = bytes.LongLength;
            c.DurationSeconds = Math.Round(timeline.Sum(v => v.Duration), 2);
            c.Music = music is null ? null : Path.GetFileName(music);
            c.EncodeSeconds = Math.Round(watch.Elapsed.TotalSeconds, 1);
            c.Status = RenderStatus.Ready;
            c.Step = "ready";
            c.FinishedAt = Now;
            await db.SaveChangesAsync(ct);
            await activity.LogAsync(c.WorkspaceId, "echo", ActivityActions.ComposeReady, new
            {
                compositionId = c.Id, packId = c.PackId, c.DurationSeconds, c.EncodeSeconds, segments = timeline.Count, c.Music,
                ffmpeg = Short(string.Join(" ", job.Args.Select(Quote)), 6000),
            }, null, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            log.LogWarning(ex, "Composition {CompositionId} failed", c.Id);
            c.Status = RenderStatus.Failed;
            c.Error = Short(ex is ProviderException or IOException ? ex.Message : $"Unexpected error: {ex.Message}", 600);
            c.FinishedAt = Now;
            await db.SaveChangesAsync(CancellationToken.None);
            await activity.LogAsync(c.WorkspaceId, "echo", ActivityActions.ComposeFailed, new
            {
                compositionId = c.Id, packId = c.PackId, step = c.Step, error = c.Error,
                ffmpeg = Short(string.Join(" ", command.Select(Quote)), 6000),
            }, null, CancellationToken.None);
            await AlertAsync(c, CancellationToken.None);
        }
        finally
        {
            try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); }
            catch (IOException) { }
        }
    }

    private sealed record PartFiles(string VoicePath, double VoiceSeconds, string? FacePath, double FaceSeconds, string Display,
        List<CaptionWord> Words);

    private static IEnumerable<CaptionChunk> Shift(IEnumerable<CaptionChunk> chunks, double offset) =>
        chunks.Select(ch => new CaptionChunk(ch.Words.Select(w => w with { Start = w.Start + offset, End = w.End + offset }).ToList()));

    private async Task<string> DownloadAsync(string key, string dir, string name, CancellationToken ct)
    {
        var path = Path.Combine(dir, name).Replace('\\', '/');
        await File.WriteAllBytesAsync(path, await storage.GetAsync(key, ct), ct);
        return path;
    }

    private async Task<string> CardAsync(FfmpegJob job, CancellationToken ct)
    {
        foreach (var f in job.Files) await File.WriteAllTextAsync(f.Path, f.Text, ct);
        await video.RunFfmpegAsync(job.Args, ct);
        return job.Output;
    }

    private static string Png(string dir, string name) => Path.Combine(dir, name + ".png").Replace('\\', '/');

    /// <summary>One track from the music folder, the same for every composition of a pack; null when the folder is empty.</summary>
    public string? PickMusic(Guid packId)
    {
        var folder = media.Value.MusicPath;
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) return null;
        var tracks = Directory.GetFiles(folder, "*.mp3").Order(StringComparer.OrdinalIgnoreCase).ToList();
        var pick = MediaRules.PickClip(tracks, packId);
        return pick?.Replace('\\', '/');
    }

    private static TimeZoneInfo Zone(string id)
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException) { return TimeZoneInfo.Utc; }
    }

    private async Task StepAsync(Composition c, string step, CancellationToken ct)
    {
        c.Step = step;
        await db.SaveChangesAsync(ct);
    }

    private async Task AlertAsync(Composition c, CancellationToken ct)
    {
        if (!telegram.IsConfigured) return;
        try
        {
            var workspace = await db.Workspaces.AsNoTracking().Where(w => w.Id == c.WorkspaceId).Select(w => w.Name).SingleAsync(ct);
            var link = $"{content.Value.WebBaseUrl.TrimEnd('/')}/studio?pack={c.PackId}";
            var text = $"⚠️ <b>Short failed</b> — {E(workspace)}\n\nStep: {E(c.Step)}\n{E(c.Error ?? "")}\n\n{E(link)}";
            await telegram.SendMessageAsync(telegram.OwnerChatId, text, null, ct);
        }
        catch (HttpRequestException ex) { log.LogWarning(ex, "Short failure alert not sent"); }
    }

    private static string Quote(string a) => a.Contains(' ') || a.Contains(';') ? $"\"{a}\"" : a;
    private static string Short(string s, int max) => s.Length <= max ? s : s[..max] + "…";
    private static string E(string s) => WebUtility.HtmlEncode(s);
}
