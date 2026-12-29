using System.Net;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SignalDesk.Core.Domain;
using SignalDesk.Core.Media;
using SignalDesk.Infrastructure.Activity;
using SignalDesk.Infrastructure.Content;
using SignalDesk.Infrastructure.Integrations;
using SignalDesk.Infrastructure.Persistence;
using SignalDesk.Infrastructure.Telegram;

namespace SignalDesk.Infrastructure.Media;

public sealed record RenderResult(bool Ok, string Message, Render? Render = null);

/// <summary>Day 8: what a new render of the current script would cost, shown before the owner confirms.</summary>
public sealed record RenderEstimate(int Characters, double FaceSeconds, long Credits, decimal Usd, string Engine, int ScriptVersion);

/// <summary>Test knobs: no waiting between polls and retries.</summary>
public sealed class RenderTiming
{
    public double PollDelayFactor { get; set; } = 1.0;
    public TimeSpan RetryDelay { get; set; } = TimeSpan.FromSeconds(5);
}

/// <summary>
/// The avatar studio. Queue a render of a pack's script; the worker then voices the hook, body and close in the
/// workspace's voice, lip-syncs the hook and the close onto a recorded base clip (Lipsync workspaces), stores every
/// file in R2 and records what each call cost. A provider error gets one retry; after that the render fails and the
/// owner gets a Telegram alert.
/// </summary>
public sealed class RenderService(SignalDeskDbContext db, ElevenLabsClient eleven, IMediaStorage storage, IVideoTools video,
    TelegramClient telegram, IActivityLogger activity, IOptions<MediaOptions> media, IOptions<ElevenLabsOptions> rates,
    IOptions<ContentOptions> content, RenderTiming timing, TimeProvider clock, ILogger<RenderService> log, ScriptTranslator translator, Echo.WorkLog work)
{
    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    public Task<Render?> FindAsync(Guid renderId, CancellationToken ct) =>
        db.Renders.Include(r => r.Assets).SingleOrDefaultAsync(r => r.Id == renderId, ct);

    /// <summary>Checks the pack and the presenter settings, then queues a render (or returns the one already running).</summary>
    public async Task<RenderResult> QueueAsync(ContentPack pack, string actor, string? requestId, CancellationToken ct)
    {
        var running = await db.Renders.Include(r => r.Assets)
            .FirstOrDefaultAsync(r => r.PackId == pack.Id && (r.Status == RenderStatus.Queued || r.Status == RenderStatus.Rendering), ct);
        if (running is not null) return new(true, "A render of this pack is already under way.", running);

        if (pack.Status is PackStatus.Writing or PackStatus.Failed) return new(false, "The pack has no finished script yet.");
        if (pack.Status == PackStatus.Discarded) return new(false, "This draft was discarded: bring it back first.");
        var script = ContentPackService.Current(pack, ContentChannel.Script);
        if (script is null || string.IsNullOrWhiteSpace(script.Body)) return new(false, "The pack has no Short script.");
        var unsupported = pack.Claims.Count(c => c.Channel == ContentChannel.Script && c.Verdict == ClaimVerdict.Unsupported);
        if (unsupported > 0) return new(false, $"The script has {unsupported} claim{(unsupported == 1 ? "" : "s")} without a source: fix {(unsupported == 1 ? "it" : "them")} before rendering.");

        var profile = await db.BrandProfiles.AsNoTracking().SingleOrDefaultAsync(b => b.WorkspaceId == pack.WorkspaceId, ct);
        var problem = Problem(profile);
        if (problem is not null) return new(false, problem);

        var render = new Render
        {
            WorkspaceId = pack.WorkspaceId, PackId = pack.Id, DraftId = script.Id, DraftVersion = script.Version,
            Engine = profile!.AvatarEngine, VoiceId = profile.VoiceId, CreatedAt = Now, CreatedBy = actor, Step = "queued",
            BaseClip = profile.AvatarEngine == AvatarEngine.Lipsync ? MediaRules.PickClip(profile.BaseClips, pack.Id) : null,
        };
        db.Renders.Add(render);
        await db.SaveChangesAsync(ct);
        await activity.LogAsync(pack.WorkspaceId, actor, ActivityActions.RenderQueued,
            new { renderId = render.Id, packId = pack.Id, engine = render.Engine.ToString(), render.BaseClip, script.Version }, requestId, ct);
        return new(true, render.Engine == AvatarEngine.Lipsync
            ? "Queued: voice, then lip sync of the hook and close (a few minutes)."
            : "Queued: voice only (about a minute).", render);
    }

    /// <summary>Estimated credits: voice for every character, plus lip sync for the hook and close (spoken at about 2.6 words a second).</summary>
    public async Task<RenderEstimate> EstimateAsync(ContentPack pack, BrandProfile? profile, CancellationToken ct) =>
        Estimate(pack, profile, await LipsyncRateAsync(ct));

    /// <summary>
    /// Lip sync credits per second as the ElevenLabs account really charged them: the average of the last five measured renders,
    /// never below the configured rate. The first renders use the configured rate.
    /// </summary>
    public async Task<double> LipsyncRateAsync(CancellationToken ct)
    {
        var renders = await db.Renders.AsNoTracking().Where(r => r.Status == RenderStatus.Ready && r.Engine == AvatarEngine.Lipsync && r.MeasuredCredits != null)
            .OrderByDescending(r => r.FinishedAt).Take(5).Select(r => new { r.Id, Measured = r.MeasuredCredits!.Value }).ToListAsync(ct);
        var ids = renders.Select(r => r.Id).ToList();
        var costs = await db.CostEntries.AsNoTracking().Where(c => c.RenderId != null && ids.Contains(c.RenderId.Value)).ToListAsync(ct);
        return MediaRules.MeasuredRate(renders.Select(r => (r.Measured,
            costs.Where(c => c.RenderId == r.Id && c.Unit == "characters").Sum(c => c.Credits),
            costs.Where(c => c.RenderId == r.Id && c.Unit == "seconds").Sum(c => c.Units))), rates.Value.LipsyncCreditsPerSecond);
    }

    private RenderEstimate Estimate(ContentPack pack, BrandProfile? profile, double lipsyncPerSecond)
    {
        var script = ContentPackService.Current(pack, ContentChannel.Script);
        var text = script?.Body ?? "";
        var parts = MediaRules.Split(text);
        var engine = profile?.AvatarEngine ?? AvatarEngine.VoiceOnly;
        var face = engine == AvatarEngine.Lipsync
            ? Math.Round((Words(parts.Hook) + Words(parts.Close)) / 2.6 + 2 * MediaRules.FacePadding, 1)
            : 0;
        var credits = MediaRules.TtsCredits(text.Length, rates.Value.TtsCreditsPerCharacter) + MediaRules.LipsyncCredits(face, lipsyncPerSecond);
        return new(text.Length, face, credits, MediaRules.Usd(credits, rates.Value.UsdPerCredit), engine.ToString(), script?.Version ?? 0);
    }

    private static int Words(string s) => s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;

    /// <summary>Why this workspace can't render, or null when it can.</summary>
    public string? Problem(BrandProfile? profile)
    {
        if (!eleven.IsConfigured) return "ELEVENLABS_API_KEY is not set in .env.";
        if (!storage.IsConfigured) return "Cloudflare R2 is not set up in .env (R2_*).";
        if (profile is null || string.IsNullOrWhiteSpace(profile.VoiceId)) return "Set the presenter's voice id in Settings → Presenter first.";
        if (profile.ShortLanguage != "en" && !translator.IsConfigured)
            return "Shorts in Hindi or Kannada need GEMINI_API_KEY: the script is translated before the voice is made.";
        if (profile.AvatarEngine == AvatarEngine.Lipsync)
        {
            if (profile.BaseClips.Count == 0) return "Add at least one base clip in Settings → Presenter, or switch to voice only.";
            var missing = profile.BaseClips.Where(c => !File.Exists(ClipPath(c))).ToList();
            if (missing.Count > 0)
                return $"Base clip{(missing.Count == 1 ? "" : "s")} not found in the base-clips folder: {string.Join(", ", missing)}.";
        }
        return null;
    }

    /// <summary>After a restart, renders that were mid-way start again from the beginning.</summary>
    public async Task<int> RequeueInterruptedAsync(CancellationToken ct)
    {
        var stuck = await db.Renders.Where(r => r.Status == RenderStatus.Rendering).ToListAsync(ct);
        foreach (var r in stuck) { r.Status = RenderStatus.Queued; r.Step = "queued (restarted)"; }
        await db.SaveChangesAsync(ct);
        return stuck.Count;
    }

    /// <summary>Renders the oldest queued render, if any. Returns it when one was processed.</summary>
    public async Task<Render?> ProcessNextAsync(CancellationToken ct)
    {
        var render = await db.Renders.Include(r => r.Assets).Where(r => r.Status == RenderStatus.Queued)
            .OrderBy(r => r.CreatedAt).FirstOrDefaultAsync(ct);
        if (render is null) return null;
        await work.RunAsync(render.WorkspaceId, WorkTasks.Voice, await TitleAsync(render.PackId, ct), render.PackId, () => ProcessAsync(render, ct));
        return render;
    }

    private async Task<string> TitleAsync(Guid packId, CancellationToken ct) =>
        await db.ContentPacks.Where(p => p.Id == packId).Join(db.Topics, p => p.TopicId, t => t.Id, (p, t) => t.Title).FirstOrDefaultAsync(ct) ?? "";

    private async Task ProcessAsync(Render render, CancellationToken ct)
    {
        var temp = Path.Combine(Path.GetTempPath(), "signaldesk-render", render.Id.ToString("N"));
        try
        {
            render.Status = RenderStatus.Rendering;
            render.StartedAt = Now;
            render.Error = null;
            db.MediaAssets.RemoveRange(render.Assets.ToList());
            render.Assets.Clear();
            await StepAsync(render, "starting", ct);
            var before = await eleven.CreditsUsedAsync(ct);

            var draft = await db.Drafts.AsNoTracking().SingleAsync(d => d.Id == render.DraftId, ct);
            var profile = await db.BrandProfiles.AsNoTracking().SingleAsync(b => b.WorkspaceId == render.WorkspaceId, ct);
            var rules = MediaRules.ParsePronunciations(profile.Pronunciations);
            var parts = MediaRules.Split(draft.Body);
            if (parts.Hook.Length == 0) throw new ProviderException("The script is empty.", 400);
            if (profile.ShortLanguage != "en")
            {
                // Day 7: Hindi or Kannada Short. The pronunciation list is for English words, so it isn't applied.
                await StepAsync(render, $"translating to {profile.ShortLanguage}", ct);
                parts = await translator.TranslateAsync(parts, profile.ShortLanguage, ct);
                rules = [];
                foreach (var (name, text) in parts.All().Where(p => p.Text.Length > 0))
                    await StoreAsync(render, name, "text", "text.txt", Encoding.UTF8.GetBytes(text), "text/plain; charset=utf-8", 0, null, ct);
            }

            var speech = new Dictionary<string, Speech>();
            foreach (var (name, text) in parts.All().Where(p => p.Text.Length > 0))
            {
                await StepAsync(render, $"voice: {name}", ct);
                var spoken = MediaRules.Pronounce(text, rules);
                var s = await RetryAsync(() => eleven.SpeakAsync(render.VoiceId, spoken, ct), ct);
                speech[name] = s;
                await StoreAsync(render, name, "voice", "mp3", s.Audio, "audio/mpeg", s.DurationSeconds, null, ct);
                await StoreAsync(render, name, "timing", "timing.json", Encoding.UTF8.GetBytes(s.TimingJson), "application/json", s.DurationSeconds, null, ct);
                Cost(render, $"tts: {name}", s.Characters, "characters", MediaRules.TtsCredits(s.Characters, rates.Value.TtsCreditsPerCharacter));
            }

            if (render.Engine == AvatarEngine.Lipsync)
            {
                var clip = ClipPath(render.BaseClip ?? throw new ProviderException("No base clip was chosen.", 400));
                if (!File.Exists(clip)) throw new ProviderException($"Base clip {render.BaseClip} is not in the base-clips folder.", 400);
                Directory.CreateDirectory(temp);
                var clipSeconds = await video.DurationAsync(clip, ct);
                var hookAudio = speech["hook"].DurationSeconds;
                var closeAudio = speech.TryGetValue("close", out var c) ? c.DurationSeconds : 0;
                var cut = MediaRules.Cut(clipSeconds, hookAudio, closeAudio)
                    ?? throw new ProviderException($"Base clip {render.BaseClip} ({clipSeconds:0} s) is too short for the hook and close ({hookAudio + closeAudio:0} s).", 400);

                var faces = new List<(string Name, double Start, double Length)> { ("hook", cut.HookStart, cut.HookLength) };
                if (closeAudio > 0) faces.Add(("close", cut.CloseStart, cut.CloseLength));
                foreach (var (name, start, length) in faces)
                {
                    await StepAsync(render, $"cutting the {name} clip", ct);
                    var piece = Path.Combine(temp, $"{name}-base.mp4");
                    await video.TrimAsync(clip, start, length, piece, ct);

                    await StepAsync(render, $"lip sync: {name}", ct);
                    var jobId = await RetryAsync(() => eleven.StartLipsyncAsync(piece, speech[name].Audio, $"SignalDesk render {render.Id:N} {name}", ct), ct);
                    var url = await WaitForLipsyncAsync(jobId, ct);
                    var bytes = await RetryAsync(() => eleven.DownloadAsync(url, ct), ct);
                    await StoreAsync(render, name, "face", "face.mp4", bytes, "video/mp4", length, jobId, ct);
                    Cost(render, $"lipsync: {name}", Math.Round(length, 2), "seconds", MediaRules.LipsyncCredits(length, rates.Value.LipsyncCreditsPerSecond));
                }
            }

            var after = await eleven.CreditsUsedAsync(ct);
            if (before is not null && after is not null && after >= before) render.MeasuredCredits = after - before;
            render.Status = RenderStatus.Ready;
            render.Step = "ready";
            render.FinishedAt = Now;
            // Day 7: a ready render is composed into the finished Short straight away.
            db.Compositions.Add(new Composition
            {
                WorkspaceId = render.WorkspaceId, PackId = render.PackId, RenderId = render.Id, DraftVersion = render.DraftVersion,
                CreatedAt = Now, CreatedBy = "echo", Step = "queued",
            });
            await db.SaveChangesAsync(ct);
            await activity.LogAsync(render.WorkspaceId, "echo", ActivityActions.RenderReady,
                new { renderId = render.Id, packId = render.PackId, assets = render.Assets.Count, render.MeasuredCredits }, null, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            log.LogWarning(ex, "Render {RenderId} failed", render.Id);
            render.Status = RenderStatus.Failed;
            render.Error = ex is ProviderException ? ex.Message : $"Unexpected error: {ex.Message}";
            if (render.Error.Length > 600) render.Error = render.Error[..600];
            render.FinishedAt = Now;
            await db.SaveChangesAsync(CancellationToken.None);
            await activity.LogAsync(render.WorkspaceId, "echo", ActivityActions.RenderFailed,
                new { renderId = render.Id, packId = render.PackId, step = render.Step, error = render.Error }, null, CancellationToken.None);
            await AlertAsync(render, CancellationToken.None);
        }
        finally
        {
            try { if (Directory.Exists(temp)) Directory.Delete(temp, recursive: true); }
            catch (IOException) { }
        }
    }

    private async Task<string> WaitForLipsyncAsync(string jobId, CancellationToken ct)
    {
        var limit = TimeSpan.FromMinutes(media.Value.MaxLipsyncMinutes);
        var polls = MediaRules.PollsWithin(limit);
        for (var i = 0; i < polls; i++)
        {
            await Task.Delay(MediaRules.PollDelay(i) * timing.PollDelayFactor, ct);
            var job = await RetryAsync(() => eleven.GetLipsyncAsync(jobId, ct), ct);
            if (job.Status == "completed")
                return job.VideoUrl ?? throw new ProviderException("The lip-sync job finished without a video.");
            if (job.Status == "failed") throw new ProviderException($"Lip sync failed: {job.Error ?? "no reason given"}", 400);
        }
        throw new ProviderException($"Lip sync still running after {media.Value.MaxLipsyncMinutes} minutes (job {jobId}).", 400);
    }

    /// <summary>One more try after a network error, a 429 or a 5xx; a 4xx answer fails at once.</summary>
    private async Task<T> RetryAsync<T>(Func<Task<T>> call, CancellationToken ct)
    {
        try { return await call(); }
        catch (ProviderException ex) when (ex.Retryable)
        {
            log.LogInformation("Provider error, retrying once: {Message}", ex.Message);
            await Task.Delay(timing.RetryDelay, ct);
            return await call();
        }
    }

    private async Task StoreAsync(Render render, string part, string kind, string fileName, byte[] bytes, string contentType,
        double seconds, string? jobId, CancellationToken ct)
    {
        var key = $"raw/{render.PackId:N}/{render.Id:N}/{part}.{fileName}";
        if (fileName.StartsWith("face", StringComparison.Ordinal)) key = $"raw/{render.PackId:N}/{render.Id:N}/{part}-{fileName}";
        var url = await RetryAsync(() => storage.PutAsync(key, bytes, contentType, ct), ct);
        var asset = new MediaAsset
        {
            RenderId = render.Id, WorkspaceId = render.WorkspaceId, PackId = render.PackId, Part = part, Kind = kind, Key = key, Url = url,
            ContentType = contentType, DurationSeconds = Math.Round(seconds, 2), Bytes = bytes.LongLength, ProviderJobId = jobId, CreatedAt = Now,
        };
        db.MediaAssets.Add(asset);
        if (!render.Assets.Contains(asset)) render.Assets.Add(asset);
        await db.SaveChangesAsync(ct);
    }

    private void Cost(Render render, string item, double units, string unit, long credits) =>
        db.CostEntries.Add(new CostEntry
        {
            WorkspaceId = render.WorkspaceId, PackId = render.PackId, RenderId = render.Id, WorkEntryId = Echo.WorkMeter.Current?.Id, Provider = "elevenlabs", Item = item,
            Units = units, Unit = unit, Credits = credits, EstimatedUsd = MediaRules.Usd(credits, rates.Value.UsdPerCredit), CreatedAt = Now,
        });

    private async Task StepAsync(Render render, string step, CancellationToken ct)
    {
        render.Step = step;
        await db.SaveChangesAsync(ct);
    }

    private async Task AlertAsync(Render render, CancellationToken ct)
    {
        if (!telegram.IsConfigured) return;
        try
        {
            var workspace = await db.Workspaces.AsNoTracking().Where(w => w.Id == render.WorkspaceId).Select(w => w.Name).SingleAsync(ct);
            var topic = await db.ContentPacks.AsNoTracking().Where(p => p.Id == render.PackId)
                .Join(db.Topics, p => p.TopicId, t => t.Id, (p, t) => t.Title).SingleOrDefaultAsync(ct) ?? "";
            var link = $"{content.Value.WebBaseUrl.TrimEnd('/')}/studio?pack={render.PackId}";
            var text = $"⚠️ <b>Render failed</b> — {E(workspace)}\n<i>{E(topic)}</i>\n\nStep: {E(render.Step)}\n{E(render.Error ?? "")}\n\n{E(link)}";
            await telegram.SendMessageAsync(telegram.OwnerChatId, text, null, ct);
        }
        catch (HttpRequestException ex)
        {
            log.LogWarning(ex, "Render failure alert not sent");
        }
    }

    public string ClipPath(string clip) => Path.Combine(media.Value.BaseClipsPath, Path.GetFileName(clip));

    private static string E(string s) => WebUtility.HtmlEncode(s);
}
