using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SignalDesk.Core.Content;
using SignalDesk.Core.Domain;
using SignalDesk.Core.Trust;
using SignalDesk.Infrastructure.Activity;
using SignalDesk.Infrastructure.Channels;
using SignalDesk.Infrastructure.Persistence;
using SignalDesk.Infrastructure.Research;
using SignalDesk.Infrastructure.Telegram;
using SignalDesk.Infrastructure.Topics;

namespace SignalDesk.Infrastructure.Content;

/// <summary>Ready, or what to check first.</summary>
public sealed record PackSignal(bool Ready, int? Trust, IReadOnlyList<string> Reasons);

public sealed record PackResult(bool Ok, string Message, ContentPack? Pack = null);

/// <summary>An edit of one draft from the web page. Fields left null keep their current value.</summary>
public sealed record DraftInput(string? Title, string? Body, string? Comment, IReadOnlyList<string>? Tags, IReadOnlyList<string>? Lines);

/// <summary>Background work: "build" (a topic id) after a Pick, "regenerate" (a pack id) from Telegram.</summary>
public sealed record ContentJob(string Kind, Guid Id, string Actor, string? Instruction = null);

/// <summary>The writer takes 20–60 seconds, so Telegram taps and web clicks hand it to this queue and return at once.</summary>
public sealed class ContentQueue
{
    private readonly Channel<ContentJob> _jobs = Channel.CreateUnbounded<ContentJob>();
    public bool Enqueue(ContentJob job) => _jobs.Writer.TryWrite(job);
    public ChannelReader<ContentJob> Reader => _jobs.Reader;
}

/// <summary>
/// Everything that happens to a content pack: write it from a picked topic, check every claim against the sources,
/// edit and regenerate, approve, publish to LinkedIn, and keep the Telegram message in step.
/// </summary>
public sealed class ContentPackService(SignalDeskDbContext db, ContentWriter writer, FactChecker checker, LinkedInClient linkedIn,
    TokenProtector protector, TelegramClient telegram, IActivityLogger activity, IOptions<ContentOptions> options, TimeProvider clock,
    TopicResearcher researcher, ILogger<ContentPackService> log, Echo.WorkLog work, FinalEditor editor)
{
    public const int MaxBody = 5000;
    /// <summary>How often Echo may correct its own drafts before a person has to look.</summary>
    public const int FixRounds = 2;
    private DateTime Now => clock.GetUtcNow().UtcDateTime;
    public bool TelegramReady => telegram.IsConfigured;

    public Task<ContentPack?> FindAsync(Guid packId, CancellationToken ct) =>
        db.ContentPacks.Include(p => p.Drafts).Include(p => p.Claims).SingleOrDefaultAsync(p => p.Id == packId, ct);

    public Task<ContentPack?> ForTopicAsync(Guid topicId, CancellationToken ct) =>
        db.ContentPacks.Include(p => p.Drafts).Include(p => p.Claims).SingleOrDefaultAsync(p => p.TopicId == topicId, ct);

    public static Draft? Current(ContentPack pack, ContentChannel channel) =>
        pack.Drafts.Where(d => d.Channel == channel && d.IsCurrent).OrderByDescending(d => d.Version).FirstOrDefault();

    public static List<Draft> Current(ContentPack pack) =>
        Enum.GetValues<ContentChannel>().Select(c => Current(pack, c)).OfType<Draft>().ToList();

    public static bool IsEditable(PackStatus s) =>
        s is PackStatus.NeedsFixes or PackStatus.AwaitingApproval or PackStatus.ReadyToPublish or PackStatus.PublishFailed;

    /// <summary>
    /// Day 6: once the LinkedIn post is out, its draft is locked, but the Short script, YouTube and Instagram texts can
    /// still be edited (they are published on later days).
    /// </summary>
    public static bool IsEditable(ContentPack pack, ContentChannel channel) =>
        IsEditable(pack.Status) || (pack.Status == PackStatus.Published && channel != ContentChannel.LinkedIn);

    /// <summary>Writes the pack for a picked topic, or returns the one it already has.</summary>
    public async Task<PackResult> BuildAsync(Topic topic, string actor, string? requestId, CancellationToken ct)
    {
        if (topic.Status != TopicStatus.Picked) return new(false, "Only a picked topic gets a content pack. Pick it first.");
        var existing = await ForTopicAsync(topic.Id, ct);
        if (existing is not null && existing.Status != PackStatus.Failed) return new(true, "This topic already has a content pack.", existing);

        var pack = existing;
        if (pack is null)
        {
            pack = new ContentPack { WorkspaceId = topic.WorkspaceId, TopicId = topic.Id, CreatedAt = Now, UpdatedAt = Now };
            db.ContentPacks.Add(pack);
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateException)
            {
                // Two builds raced (a Pick and the script, say): the other one owns the pack.
                db.ChangeTracker.Clear();
                var other = await ForTopicAsync(topic.Id, ct);
                if (other is not null) return new(true, "This topic already has a content pack.", other);
                throw;
            }
        }
        pack.Status = PackStatus.Writing;
        pack.UpdatedAt = Now;
        await db.SaveChangesAsync(ct);

        try
        {
            await work.RunAsync(pack.WorkspaceId, WorkTasks.Write, topic.Title, pack.Id, () => WriteAndCheckAsync(pack, topic, "writer", ct));
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            log.LogError(ex, "Content pack for topic {TopicId} failed", topic.Id);
            pack.Status = PackStatus.Failed;
            pack.StatusReason = ex.Message;
            await db.SaveChangesAsync(CancellationToken.None);
            return new(false, $"Writing failed: {ex.Message}", pack);
        }
        await activity.LogAsync(pack.WorkspaceId, actor, ActivityActions.PackBuilt,
            new { packId = pack.Id, topicId = topic.Id, topic.Title, pack.WrittenBy, status = pack.Status.ToString(), unsupported = Unsupported(pack) },
            requestId, ct);
        return new(true, pack.Status == PackStatus.NeedsFixes ? "Pack written; some claims need a source." : "Pack written and checked.", pack);
    }

    /// <summary>Writes all four drafts again (new versions) and checks them.</summary>
    public async Task<PackResult> RegenerateAsync(ContentPack pack, string actor, string? requestId, CancellationToken ct)
    {
        if (!IsEditable(pack.Status) && pack.Status != PackStatus.Failed) return new(false, Locked(pack.Status), pack);
        var topic = await db.Topics.SingleAsync(t => t.Id == pack.TopicId, ct);
        pack.Status = PackStatus.Writing;
        pack.UpdatedAt = Now;
        await db.SaveChangesAsync(ct);
        await RefreshTelegramAsync(pack, ct, "Echo is rewriting this draft…");
        try
        {
            await work.RunAsync(pack.WorkspaceId, WorkTasks.Rewrite, topic.Title, pack.Id, () => WriteAndCheckAsync(pack, topic, "regenerate", ct));
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            log.LogError(ex, "Regenerating pack {PackId} failed", pack.Id);
            pack.Status = PackStatus.Failed;
            pack.StatusReason = ex.Message;
            await db.SaveChangesAsync(CancellationToken.None);
            return new(false, $"Writing failed: {ex.Message}", pack);
        }
        await activity.LogAsync(pack.WorkspaceId, actor, ActivityActions.PackRegenerated,
            new { packId = pack.Id, pack.WrittenBy, status = pack.Status.ToString() }, requestId, ct);
        await RefreshTelegramAsync(pack, ct);
        return new(true, "Rewritten and checked again.", pack);
    }

    /// <summary>Saves an edit as a new version and checks the claims again. Approval has to be given again.</summary>
    public async Task<PackResult> EditAsync(ContentPack pack, ContentChannel channel, DraftInput input, string actor, string? requestId, CancellationToken ct)
    {
        if (!IsEditable(pack, channel)) return new(false, Locked(pack.Status), pack);
        return await WhileWritingAsync(pack, channel, () => SaveVersionAsync(pack, channel, input, actor, "edit", ActivityActions.PackEdited, null, requestId, ct));
    }

    /// <summary>Day 8: one draft rewritten with an instruction (or written again from scratch when it is empty).</summary>
    public async Task<PackResult> RewriteDraftAsync(ContentPack pack, ContentChannel channel, string instruction, string actor, string? requestId,
        CancellationToken ct)
    {
        if (!IsEditable(pack, channel)) return new(false, Locked(pack.Status), pack);
        instruction = (instruction ?? "").Trim();
        if (instruction.Length > ContentRules.InstructionMax) return new(false, $"Keep the instruction under {ContentRules.InstructionMax:N0} characters.", pack);
        if (instruction.Length == 0) instruction = "Write a fresh version with a different opening; same facts.";
        var current = Current(pack, channel);
        if (current is null) return new(false, "This pack has no such draft.", pack);
        var topic = await db.Topics.AsNoTracking().SingleAsync(t => t.Id == pack.TopicId, ct);
        var workspace = await db.Workspaces.Include(w => w.BrandProfile).SingleAsync(w => w.Id == pack.WorkspaceId, ct);
        var settings = await SettingsFor(workspace.Id, ct);
        var sources = await SourcesAsync(topic, ct);
        return await WhileWritingAsync(pack, channel, async () =>
        {
            var result = await work.RunAsync(pack.WorkspaceId, WorkTasks.Rewrite, topic.Title, pack.Id,
                () => writer.RewriteAsync(new WriterInput(workspace, workspace.BrandProfile, settings, topic, sources), channel, current, instruction, ct));
            if (result.Draft is null) return new(false, string.Join(" ", result.Notes), pack);
            var d = result.Draft;
            var saved = await SaveVersionAsync(pack, channel, new DraftInput(d.Title, d.Body, d.Comment, d.Tags, d.Lines), actor, "rewrite",
                ActivityActions.PackRewritten, new { instruction, writtenBy = result.WrittenBy }, requestId, ct);
            if (!saved.Ok) return saved;
            var note = result.Notes.Count > 0 ? " " + string.Join(" ", result.Notes) : "";
            return saved with { Message = $"Rewritten{(instruction.Length <= 80 ? $" ({instruction.TrimEnd('.')})" : " with your instruction")}. " + saved.Message + note };
        });
    }

    /// <summary>
    /// Writing and checking take a minute or two. Meanwhile nobody can approve the LinkedIn text that is about to be replaced; when it
    /// doesn't work out, the pack is as it was.
    /// </summary>
    private async Task<PackResult> WhileWritingAsync(ContentPack pack, ContentChannel channel, Func<Task<PackResult>> change)
    {
        if (channel != ContentChannel.LinkedIn) return await change();
        var before = pack.Status;
        pack.Status = PackStatus.Writing;
        pack.UpdatedAt = Now;
        await db.SaveChangesAsync(CancellationToken.None);
        var ok = false;
        try
        {
            var result = await change();
            ok = result.Ok;
            return result;
        }
        finally
        {
            if (!ok)
            {
                pack.Status = before;
                await db.SaveChangesAsync(CancellationToken.None);
            }
        }
    }

    /// <summary>Day 8: makes an earlier version the current one again (as a new version, so nothing is lost).</summary>
    public async Task<PackResult> RestoreAsync(ContentPack pack, ContentChannel channel, int version, string actor, string? requestId, CancellationToken ct)
    {
        if (!IsEditable(pack, channel)) return new(false, Locked(pack.Status), pack);
        var old = pack.Drafts.FirstOrDefault(d => d.Channel == channel && d.Version == version);
        if (old is null) return new(false, $"There is no version {version}.", pack);
        if (old.IsCurrent) return new(false, $"Version {version} is already the current one.", pack);
        var saved = await WhileWritingAsync(pack, channel, () => SaveVersionAsync(pack, channel, new DraftInput(old.Title, old.Body, old.Comment, old.Tags, old.Lines), actor, "restore",
            ActivityActions.PackRestored, new { restoredVersion = version }, requestId, ct));
        return saved.Ok ? saved with { Message = $"Version {version} restored. " + saved.Message } : saved;
    }

    private async Task<PackResult> SaveVersionAsync(ContentPack pack, ContentChannel channel, DraftInput input, string actor, string origin,
        string action, object? extra, string? requestId, CancellationToken ct)
    {
        var current = Current(pack, channel);
        var body = (input.Body ?? current?.Body ?? "").Replace("\r\n", "\n").Trim();
        var title = (input.Title ?? current?.Title ?? "").Trim();
        var comment = (input.Comment ?? current?.Comment ?? "").Replace("\r\n", "\n").Trim();
        var tags = (input.Tags ?? current?.Tags ?? []).Select(t => t.Trim()).Where(t => t.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var lines = (input.Lines ?? current?.Lines ?? []).Select(t => t.Trim()).Where(t => t.Length > 0).ToList();

        var problems = new List<string>();
        if (body.Length == 0) problems.Add("The text can't be empty.");
        if (body.Length > MaxBody) problems.Add($"Keep the text under {MaxBody:N0} characters.");
        if (title.Length > ContentRules.YouTubeTitleHardLimit) problems.Add($"Keep the title under {ContentRules.YouTubeTitleHardLimit} characters.");
        if (comment.Length > 1250) problems.Add("Keep the comment under 1,250 characters.");
        if (tags.Count > 20 || tags.Any(t => t.Length > 60)) problems.Add("Use at most 20 tags of up to 60 characters.");
        if (lines.Count > 6 || lines.Any(l => l.Length > 80)) problems.Add("Use at most 6 headlines of up to 80 characters.");
        if (problems.Count > 0) return new(false, string.Join(" ", problems), pack);

        AddVersion(pack, channel, title, body, comment, tags, lines, actor, origin, Now);
        var topic = await db.Topics.AsNoTracking().SingleAsync(t => t.Id == pack.TopicId, ct);
        // Only the edited draft is checked again; the other drafts keep their verdicts.
        await work.RunAsync(pack.WorkspaceId, WorkTasks.Check, topic.Title, pack.Id, () => RecheckAsync(pack, topic, ct, [channel]));
        await activity.LogAsync(pack.WorkspaceId, actor, action,
            new { packId = pack.Id, channel = channel.ToString(), version = Current(pack, channel)?.Version, unsupported = Unsupported(pack), extra }, requestId, ct);
        if (channel == ContentChannel.LinkedIn) await RefreshTelegramAsync(pack, ct);
        var open = pack.Claims.Count(c => c.Channel == channel && c.Verdict == ClaimVerdict.Unsupported);
        return new(true, open > 0 ? $"Saved. {open} claim{(open == 1 ? "" : "s")} in this draft still need{(open == 1 ? "s" : "")} a source." : "Saved and checked.", pack);
    }

    /// <summary>What Approve would do right now.</summary>
    public async Task<PublishCheck> CheckAsync(ContentPack pack, Workspace workspace, CancellationToken ct)
    {
        var conn = await db.ChannelConnections.AsNoTracking()
            .SingleOrDefaultAsync(c => c.WorkspaceId == pack.WorkspaceId && c.Channel == LinkedInConnector.Channel, ct);
        var li = Current(pack, ContentChannel.LinkedIn);
        return PublishRules.Check(workspace.Kind, workspace.PermissionLevel, Unsupported(pack, ContentChannel.LinkedIn), ContentRules.BlockingIssues(li?.Body ?? ""),
            conn is not null, conn is not null && conn.ExpiresAt <= Now, workspace.PausedAt is not null);
    }

    /// <summary>The owner approves: the pack publishes, or stops at ready to publish when this workspace can't.</summary>
    public async Task<PackResult> ApproveAsync(ContentPack pack, string actor, string via, string? requestId, CancellationToken ct)
    {
        switch (pack.Status)
        {
            case PackStatus.Writing: return new(false, "Echo is still writing this pack.", pack);
            case PackStatus.Publishing: return new(false, "Publishing is already under way.", pack);
            case PackStatus.Published: return new(true, "Already published.", pack);
            case PackStatus.Failed: return new(false, "The writer failed on this pack: regenerate it first.", pack);
            case PackStatus.Discarded: return new(false, Locked(pack.Status), pack);
        }
        var workspace = await db.Workspaces.SingleAsync(w => w.Id == pack.WorkspaceId, ct);
        var check = await CheckAsync(pack, workspace, ct);
        if (check.Decision == PublishDecision.Blocked) return new(false, check.Reason, pack);
        // One tap on a phone must not publish what Echo itself advises against: that takes a look at the reasons in the Studio.
        if (via == "telegram" && await HoldReasonAsync(pack, ct) is { } hold) return new(false, hold, pack);

        pack.ApprovedAt = Now;
        pack.ApprovedBy = actor;
        pack.ApprovedVia = via;
        pack.UpdatedAt = Now;
        await activity.LogAsync(pack.WorkspaceId, actor, ActivityActions.PackApproved,
            new { packId = pack.Id, via, decision = check.Decision.ToString() }, requestId, ct);

        if (check.Decision == PublishDecision.ReadyOnly)
        {
            pack.Status = PackStatus.ReadyToPublish;
            pack.StatusReason = check.Reason;
            await db.SaveChangesAsync(ct);
            await RefreshTelegramAsync(pack, ct);
            return new(true, $"Approved. {check.Reason}", pack);
        }
        return await PublishAsync(pack, actor, requestId, ct);
    }

    public const string ScheduledPrefix = "Scheduled:";

    /// <summary>
    /// Day 10: the owner approves the LinkedIn post to go out later. The pack waits at ready to publish with the time as
    /// its reason; the scheduler posts it then (an edit before that withdraws the approval, and the scheduler stops).
    /// </summary>
    public async Task<PackResult> ApproveForLaterAsync(ContentPack pack, DateTime at, string actor, string via, string? requestId, CancellationToken ct)
    {
        switch (pack.Status)
        {
            case PackStatus.Writing: return new(false, "Echo is still writing this pack.", pack);
            case PackStatus.Publishing: return new(false, "Publishing is already under way.", pack);
            case PackStatus.Published: return new(false, "This post is already on LinkedIn.", pack);
            case PackStatus.Failed: return new(false, "The writer failed on this pack: regenerate it first.", pack);
            case PackStatus.Discarded: return new(false, Locked(pack.Status), pack);
        }
        var workspace = await db.Workspaces.SingleAsync(w => w.Id == pack.WorkspaceId, ct);
        var check = await CheckAsync(pack, workspace, ct);
        if (check.Decision == PublishDecision.Blocked) return new(false, check.Reason, pack);
        if (check.Decision == PublishDecision.ReadyOnly) return new(false, $"Can't schedule: {check.Reason}", pack);
        var first = pack.ApprovedAt is null;
        pack.ApprovedAt ??= Now;
        pack.ApprovedBy ??= actor;
        pack.ApprovedVia ??= via;
        pack.Status = PackStatus.ReadyToPublish;
        pack.StatusReason = $"{ScheduledPrefix} posts on LinkedIn at {TopicCards.WhenText(at, workspace.Timezone)}.";
        pack.UpdatedAt = Now;
        await db.SaveChangesAsync(ct);
        if (first)
            await activity.LogAsync(pack.WorkspaceId, actor, ActivityActions.PackApproved,
                new { packId = pack.Id, via, decision = "Scheduled", at }, requestId, ct);
        await RefreshTelegramAsync(pack, ct);
        return new(true, pack.StatusReason, pack);
    }

    /// <summary>Day 10: a cancelled LinkedIn schedule takes its approval back with it (approve again to post).</summary>
    public async Task UnscheduleAsync(ContentPack pack, CancellationToken ct)
    {
        if (pack.Status != PackStatus.ReadyToPublish || pack.StatusReason?.StartsWith(ScheduledPrefix, StringComparison.Ordinal) != true) return;
        pack.Status = PackStatus.AwaitingApproval;
        pack.StatusReason = null;
        pack.ApprovedAt = null;
        pack.ApprovedBy = null;
        pack.ApprovedVia = null;
        pack.UpdatedAt = Now;
        await db.SaveChangesAsync(ct);
        await RefreshTelegramAsync(pack, ct);
    }

    /// <summary>The owner doesn't want this draft: it leaves every to-do list. Only while nothing of it is out or planned.</summary>
    public async Task<PackResult> DiscardAsync(ContentPack pack, string actor, string? requestId, CancellationToken ct)
    {
        if (pack.Status == PackStatus.Discarded) return new(true, "Already discarded.", pack);
        if (pack.Status is PackStatus.Writing or PackStatus.Publishing) return new(false, Locked(pack.Status), pack);
        if (pack.Status == PackStatus.Published || await db.Publications.AnyAsync(p => p.PackId == pack.Id && p.Succeeded, ct))
            return new(false, "Part of this is already published, so it can't be discarded.", pack);
        if (await db.ScheduledPosts.AnyAsync(s => s.PackId == pack.Id && (s.Status == ScheduleStatus.Scheduled || s.Status == ScheduleStatus.Publishing), ct))
            return new(false, "A post of this draft is scheduled: cancel it first.", pack);
        pack.Status = PackStatus.Discarded;
        await ClearAsync(pack, actor, ActivityActions.PackDiscarded, requestId, ct);
        return new(true, "Discarded. Nothing was posted.", pack);
    }

    public async Task<PackResult> BringBackAsync(ContentPack pack, string actor, string? requestId, CancellationToken ct)
    {
        if (pack.Status != PackStatus.Discarded) return new(false, "This draft is not discarded.", pack);
        pack.Status = Current(pack, ContentChannel.LinkedIn) is null ? PackStatus.Failed
            : Unsupported(pack, ContentChannel.LinkedIn) > 0 ? PackStatus.NeedsFixes : PackStatus.AwaitingApproval;
        await ClearAsync(pack, actor, ActivityActions.PackBroughtBack, requestId, ct);
        return new(true, "It is back and waits for your approval.", pack);
    }

    /// <summary>Both ways round, earlier approvals no longer count.</summary>
    private async Task ClearAsync(ContentPack pack, string actor, string action, string? requestId, CancellationToken ct)
    {
        (pack.StatusReason, pack.ApprovedAt, pack.ApprovedBy, pack.ApprovedVia) = (null, null, null, null);
        (pack.VideoApprovedAt, pack.VideoApprovedBy, pack.VideoApprovedVia, pack.VideoCompositionId) = (null, null, null, null);
        pack.UpdatedAt = Now;
        await db.SaveChangesAsync(ct);
        await activity.LogAsync(pack.WorkspaceId, actor, action, new { packId = pack.Id }, requestId, ct);
        await RefreshTelegramAsync(pack, ct);
    }

    /// <summary>Posts the approved LinkedIn draft. Safe to call again: a pack is never posted twice.</summary>
    public async Task<PackResult> PublishAsync(ContentPack pack, string actor, string? requestId, CancellationToken ct)
    {
        if (pack.ApprovedAt is null) return new(false, "Approve the pack first.", pack);
        if (pack.Status == PackStatus.Published) return new(true, "Already published.", pack);
        if (pack.Status == PackStatus.Publishing) return new(false, "Publishing is already under way.", pack);
        if (pack.Status is PackStatus.Writing or PackStatus.Failed or PackStatus.NeedsFixes) return new(false, Locked(pack.Status), pack);

        var workspace = await db.Workspaces.SingleAsync(w => w.Id == pack.WorkspaceId, ct);
        var check = await CheckAsync(pack, workspace, ct);
        if (check.Decision == PublishDecision.Blocked) return new(false, check.Reason, pack);
        if (check.Decision == PublishDecision.ReadyOnly)
        {
            pack.Status = PackStatus.ReadyToPublish;
            pack.StatusReason = check.Reason;
            await db.SaveChangesAsync(ct);
            return new(false, check.Reason, pack);
        }
        var done = await db.Publications.AsNoTracking()
            .FirstOrDefaultAsync(p => p.PackId == pack.Id && p.Channel == ContentChannel.LinkedIn && p.Succeeded, ct);
        if (done is not null)
        {
            pack.Status = PackStatus.Published;
            await db.SaveChangesAsync(ct);
            return new(true, "Already published.", pack);
        }

        var draft = Current(pack, ContentChannel.LinkedIn)!;
        var conn = await db.ChannelConnections.SingleAsync(c => c.WorkspaceId == pack.WorkspaceId && c.Channel == LinkedInConnector.Channel, ct);
        pack.Status = PackStatus.Publishing;
        pack.UpdatedAt = Now;
        await db.SaveChangesAsync(ct);

        var publication = new Publication
        {
            WorkspaceId = pack.WorkspaceId, PackId = pack.Id, DraftId = draft.Id, Channel = ContentChannel.LinkedIn, CreatedAt = Now, CreatedBy = actor,
        };
        try
        {
            string token;
            try { token = protector.Unprotect(conn.ProtectedToken); }
            catch (CryptographicException) { throw new HttpRequestException("The stored LinkedIn token can't be read any more: reconnect LinkedIn in Settings."); }

            var urn = await linkedIn.CreatePostAsync(token, conn.AccountId, LittleText.Escape(draft.Body), ct);
            publication.Succeeded = true;
            publication.ExternalId = urn;
            publication.Url = LinkedInClient.PostUrl(urn);
            if (draft.Comment.Length > 0)
            {
                try { publication.CommentId = await linkedIn.CreateCommentAsync(token, conn.AccountId, urn, draft.Comment, ct) ?? "added"; }
                catch (HttpRequestException ex)
                {
                    log.LogWarning("LinkedIn links comment failed: {Message}", ex.Message);
                    pack.Notes = [.. pack.Notes, $"The post is live, but the comment with the links failed ({ex.Message}). Add it by hand."];
                }
            }
            conn.LastUsedAt = Now;
            pack.Status = PackStatus.Published;
            pack.StatusReason = null;
        }
        catch (HttpRequestException ex)
        {
            log.LogWarning("LinkedIn publish failed for pack {PackId}: {Message}", pack.Id, ex.Message);
            publication.Succeeded = false;
            publication.Error = ex.Message.Length > 500 ? ex.Message[..500] : ex.Message;
            pack.Status = PackStatus.PublishFailed;
            pack.StatusReason = publication.Error;
        }
        pack.UpdatedAt = Now;
        db.Publications.Add(publication);
        await db.SaveChangesAsync(CancellationToken.None);
        await activity.LogAsync(pack.WorkspaceId, actor, publication.Succeeded ? ActivityActions.PackPublished : ActivityActions.PackPublishFailed,
            new { packId = pack.Id, channel = "linkedin", publication.Url, publication.Error }, requestId, CancellationToken.None);
        await RefreshTelegramAsync(pack, CancellationToken.None);
        return publication.Succeeded
            ? new(true, $"Published on LinkedIn: {publication.Url}", pack)
            : new(false, $"LinkedIn refused the post: {publication.Error}", pack);
    }

    /// <summary>Sends the LinkedIn draft to the owner's Telegram with Approve / Edit on web / Regenerate.</summary>
    public async Task<bool> SendToTelegramAsync(ContentPack pack, string? requestId, CancellationToken ct)
    {
        if (!telegram.IsConfigured || pack.Status is PackStatus.Writing or PackStatus.Failed or PackStatus.Discarded) return false;
        var (text, buttons) = await TelegramViewAsync(pack, null, ct);
        // Sent again: the older copy loses its buttons, so an Approve there can't approve text it no longer shows.
        if (pack.TelegramMessageId is { } old)
        {
            try { await telegram.EditMessageAsync(telegram.OwnerChatId, old, "✍️ <i>Older copy of this draft. Use the newest message below.</i>", null, ct); }
            catch (HttpRequestException ex) { log.LogDebug("Old pack message {MessageId} not updated: {Message}", old, ex.Message); }
        }
        try
        {
            pack.TelegramMessageId = await telegram.SendMessageAsync(telegram.OwnerChatId, text, buttons, ct);
            pack.SentAt = Now;
            await db.SaveChangesAsync(ct);
            await activity.LogAsync(pack.WorkspaceId, "echo", ActivityActions.PackSent, new { packId = pack.Id, via = "telegram" }, requestId, ct);
            return true;
        }
        catch (HttpRequestException ex)
        {
            log.LogWarning(ex, "Pack {PackId} not sent to Telegram", pack.Id);
            return false;
        }
    }

    /// <summary>Brings the Telegram message in line with the pack (new text, decision line, buttons).</summary>
    public async Task RefreshTelegramAsync(ContentPack pack, CancellationToken ct, string? warning = null)
    {
        if (pack.TelegramMessageId is null || !telegram.IsConfigured) return;
        try
        {
            var (text, buttons) = await TelegramViewAsync(pack, warning, ct);
            await telegram.EditMessageAsync(telegram.OwnerChatId, pack.TelegramMessageId.Value, text, buttons, ct);
        }
        catch (HttpRequestException ex)
        {
            // "message is not modified" lands here too; nothing to do.
            log.LogDebug("Pack {PackId} Telegram message not updated: {Message}", pack.Id, ex.Message);
        }
    }

    /// <summary>The web page link for a pack (Telegram's "Edit on web").</summary>
    public string WebLink(ContentPack pack) => $"{options.Value.WebBaseUrl.TrimEnd('/')}/studio?pack={pack.Id}";

    public async Task<ContentSettings> SettingsFor(Guid workspaceId, CancellationToken ct) =>
        await db.ContentSettings.SingleOrDefaultAsync(s => s.WorkspaceId == workspaceId, ct)
        ?? new ContentSettings { WorkspaceId = workspaceId, UpdatedAt = Now };

    /// <summary>
    /// The topic's numbered sources as the writer sees them. When the pages were read in full, that is only the proven facts of
    /// each page, with their limits; otherwise the news items' summaries.
    /// </summary>
    public async Task<List<PackSource>> SourcesAsync(Topic topic, CancellationToken ct)
    {
        if (SheetOf(topic) is { } sheet && ReadPages(sheet) is { Count: > 0 } pages)
        {
            var limits = sheet.Limits.Count > 0 ? " Conditions to respect: " + string.Join("; ", sheet.Limits) + "." : "";
            return pages.Select((p, i) => Source(p, i + 1, string.Join(" ", sheet.Verified.Where(f => f.Page == p.Number).Select(f =>
                $"FACT{(f.Text.StartsWith('“') ? " (the source's own words: put them in your words, add nothing)" : "")}: {f.Text.TrimEnd('.')}{(f.SelfReported ? $" (figure reported by {(f.SaidBy.Length > 0 ? f.SaidBy : "the maker")}, not independently measured: say so)" : "")}."))
                + (i == 0 ? limits : ""))).ToList();
        }
        return await NewsSourcesAsync(topic, ct);
    }

    /// <summary>The same numbered sources with the page's full text, for the fact-check.</summary>
    public async Task<List<PackSource>> EvidenceAsync(Topic topic, CancellationToken ct)
    {
        if (SheetOf(topic) is not { } sheet || ReadPages(sheet) is not { Count: > 0 } pages) return await NewsSourcesAsync(topic, ct);
        var texts = await db.TopicPages.AsNoTracking().Where(p => p.TopicId == topic.Id).ToDictionaryAsync(p => p.Number, p => p.Text, ct);
        return pages.Select((p, i) => Source(p, i + 1, texts.GetValueOrDefault(p.Number)
            ?? string.Join(" ", sheet.Verified.Where(f => f.Page == p.Number).Select(f => f.Quote)))).ToList();
    }

    /// <summary>Pages that count as evidence: read, stating the main news, with at least one proven fact on the sheet. The original comes first.</summary>
    private static List<SheetPage> ReadPages(FactSheet sheet) => !sheet.Verified.Any() ? []
        : sheet.Pages.Where(p => p.Read && p.Confirms).OrderBy(p => p.Role == PageRole.Original ? 0 : 1).ThenBy(p => p.Number).ToList();

    private static PackSource Source(SheetPage p, int number, string summary) => new(number, p.Url, SiteRecord.Name(p.Site),
        p.Title.Length > 0 ? p.Title : p.Site, summary, p.Role == PageRole.Original ? 5 : SiteRecord.IsKnownOutlet(p.Site) ? 4 : 2, false);

    private async Task<List<PackSource>> NewsSourcesAsync(Topic topic, CancellationToken ct)
    {
        var items = await db.TopicSources.AsNoTracking().Where(s => s.TopicId == topic.Id).Select(s => s.NewsItem!).ToListAsync(ct);
        var list = new List<PackSource>();
        foreach (var n in items.OrderByDescending(i => i.MaxSourceWeight).ThenByDescending(i => i.PublishedAt))
        {
            var summary = n.Summary.Length > 700 ? n.Summary[..700] + "…" : n.Summary;
            list.Add(new PackSource(0, n.Url, n.SourceNames.FirstOrDefault() ?? ContentRules.Host(n.Url), n.Title, summary,
                n.MaxSourceWeight, n.Origin == SourceKind.GroundedSearch));
            foreach (var also in n.AlsoUrls)
                list.Add(new PackSource(0, also, ContentRules.Host(also), n.Title, summary, Math.Max(1, n.MaxSourceWeight - 1), false));
        }
        if (list.Count == 0)
            list.AddRange(topic.Links.Select(l => new PackSource(0, l, ContentRules.Host(l), topic.Title, topic.WhatHappened, 3, false)));
        return list.Take(Math.Max(1, options.Value.MaxSources)).Select((s, i) => s with { Number = i + 1 }).ToList();
    }

    public static int Unsupported(ContentPack pack) => pack.Claims.Count(c => c.Verdict == ClaimVerdict.Unsupported);

    public static int Unsupported(ContentPack pack, params ContentChannel[] channels) =>
        pack.Claims.Count(c => c.Verdict == ClaimVerdict.Unsupported && channels.Contains(c.Channel));

    /// <summary>The texts that go out with the Short (Day 9 YouTube, Day 10 Instagram).</summary>
    public static readonly ContentChannel[] VideoChannels = [ContentChannel.Script, ContentChannel.YouTube, ContentChannel.Instagram];

    /// <summary>Day 8: what approving the Short would do now, and the finished Short it would approve.</summary>
    public async Task<(PublishCheck Check, Composition? Short)> VideoCheckAsync(ContentPack pack, CancellationToken ct)
    {
        var latest = await db.Compositions.AsNoTracking().Where(c => c.PackId == pack.Id && c.Status == RenderStatus.Ready)
            .OrderByDescending(c => c.FinishedAt).FirstOrDefaultAsync(ct);
        var script = Current(pack, ContentChannel.Script);
        if (VideoTextProblem(pack) is { } problem) return (new(PublishDecision.Blocked, problem), latest);
        if (latest is null) return (new(PublishDecision.Blocked, "There is no finished Short yet: render the video first."), null);
        var render = await db.Renders.AsNoTracking().Where(r => r.Id == latest.RenderId).Select(r => new { r.DraftVersion }).SingleAsync(ct);
        if (script is not null && render.DraftVersion != script.Version)
            return (new(PublishDecision.Blocked, $"The voice is from script v{render.DraftVersion}, but the script is now v{script.Version}: render the video again."), latest);
        if (script is not null && latest.DraftVersion != script.Version)
            return (new(PublishDecision.Blocked, $"The Short's cards are from script v{latest.DraftVersion}: re-compose it first."), latest);
        var workspace = await db.Workspaces.AsNoTracking().SingleAsync(w => w.Id == pack.WorkspaceId, ct);
        if (workspace.PermissionLevel == PermissionLevel.L1)
            return (new(PublishDecision.ReadyOnly, "Drafts only (L1): the approval is recorded, but Echo never publishes here."), latest);
        if (workspace.Kind == WorkspaceKind.Fictional)
            return (new(PublishDecision.ReadyOnly, "Fictional workspace: the approval is recorded; no real channel is connected."), latest);
        return (new(PublishDecision.Publish, "Approve the Short, then upload it to YouTube and publish it on Instagram."), latest);
    }

    /// <summary>What in the script, YouTube or Instagram text stands in the way of a Short, or null. Known before a video is made, so no credits are spent on one that can't go out.</summary>
    public static string? VideoTextProblem(ContentPack pack)
    {
        var bad = Unsupported(pack, VideoChannels);
        if (bad > 0) return $"{bad} claim{(bad == 1 ? "" : "s")} in the script, YouTube or Instagram text {(bad == 1 ? "has" : "have")} no source: fix {(bad == 1 ? "it" : "them")} first.";
        var advice = VideoChannels.Select(c => Current(pack, c)).Where(d => d is not null).SelectMany(d => AdviceRules.Problems(string.Join('\n', [d!.Title, d.Body, .. d.Lines]))).Distinct().ToList();
        return advice.Count > 0 ? string.Join(" ", advice) : null;
    }

    /// <summary>Is the Short approved, and is the approval for the newest finished Short?</summary>
    public static bool VideoApproved(ContentPack pack, Composition? latest) =>
        pack.VideoApprovedAt is not null && latest is not null && pack.VideoCompositionId == latest.Id;

    /// <summary>Day 8: the owner approves the finished Short (independently of the LinkedIn post).</summary>
    public async Task<PackResult> ApproveVideoAsync(ContentPack pack, string actor, string via, string? requestId, CancellationToken ct)
    {
        if (pack.Status is PackStatus.Writing or PackStatus.Failed or PackStatus.Discarded) return new(false, Locked(pack.Status), pack);
        var (check, latest) = await VideoCheckAsync(pack, ct);
        if (check.Decision == PublishDecision.Blocked) return new(false, check.Reason, pack);
        if (VideoApproved(pack, latest)) return new(true, "This Short is already approved.", pack);
        pack.VideoApprovedAt = Now;
        pack.VideoApprovedBy = actor;
        pack.VideoApprovedVia = via;
        pack.VideoCompositionId = latest!.Id;
        pack.UpdatedAt = Now;
        await db.SaveChangesAsync(ct);
        await activity.LogAsync(pack.WorkspaceId, actor, ActivityActions.PackVideoApproved,
            new { packId = pack.Id, compositionId = latest.Id, via, decision = check.Decision.ToString() }, requestId, ct);
        return new(true, $"Short approved. {check.Reason}", pack);
    }

    /// <summary>Day 8: an editor (or the owner) asks for approval: the LinkedIn draft goes to the owner's Telegram.</summary>
    public async Task<PackResult> RequestApprovalAsync(ContentPack pack, string actor, string? requestId, CancellationToken ct)
    {
        if (!telegram.IsConfigured) return new(false, "Telegram is not set up, so the owner can't be asked there. Tell them the Studio link.", pack);
        if (!await SendToTelegramAsync(pack, requestId, ct)) return new(false, "Not sent: the pack is being written, or Telegram refused it.", pack);
        await activity.LogAsync(pack.WorkspaceId, actor, ActivityActions.PackApprovalRequested, new { packId = pack.Id }, requestId, ct);
        return new(true, "Sent to the owner on Telegram for approval.", pack);
    }

    private async Task WriteAndCheckAsync(ContentPack pack, Topic topic, string origin, CancellationToken ct)
    {
        var workspace = await db.Workspaces.Include(w => w.BrandProfile).SingleAsync(w => w.Id == pack.WorkspaceId, ct);
        var settings = await SettingsFor(workspace.Id, ct);
        await EnsureResearchAsync(topic, ct);
        var sources = await SourcesAsync(topic, ct);
        var written = await writer.WriteAsync(new WriterInput(workspace, workspace.BrandProfile, settings, topic, sources), ct);
        var now = Now;
        foreach (var d in ContentRules.Compose(written.Pack, ContentRules.RankLinks(sources), settings.LinkPlacement, settings.AllowEmoji))
            AddVersion(pack, d.Channel, d.Title, d.Body, d.Comment, d.Tags, d.Lines, "echo", origin, now);
        pack.WrittenBy = written.WrittenBy;
        pack.Notes = written.Notes;
        await RecheckAsync(pack, topic, ct, ownWork: true);
        if (written.WrittenBy.StartsWith("gemini", StringComparison.Ordinal))
            await FixAsync(pack, topic, new WriterInput(workspace, workspace.BrandProfile, settings, topic, sources), ct);
    }

    /// <summary>
    /// The strict review found lines without backing. Where the final editor gave the better words, those are put in as they are;
    /// the writer only gets what is left. Everything is checked again, at most twice, and once more after a last
    /// round that only puts in the editor's words (31 Dec 2026: it knew the right sentences and left them to the owner).
    /// What is still open after that is shown to the owner as "Check this".
    /// </summary>
    private async Task FixAsync(ContentPack pack, Topic topic, WriterInput input, CancellationToken ct)
    {
        var corrected = 0;
        for (var round = 1; round <= FixRounds + 1; round++)
        {
            var open = pack.Claims.Where(c => c.Verdict == ClaimVerdict.Unsupported).GroupBy(c => c.Channel).ToList();
            if (open.Count == 0) break;
            pack.Status = PackStatus.Writing;   // nobody can approve a draft that is being corrected
            await db.SaveChangesAsync(ct);
            var changed = new Dictionary<ContentChannel, int>();
            foreach (var g in open)
            {
                if (Current(pack, g.Key) is not { } draft) continue;
                var before = g.Count();
                var (d, left) = FinalEditor.Corrected(draft, g.ToList());
                if (left.Count > 0 && round <= FixRounds)
                {
                    var half = new Draft { PackId = pack.Id, Channel = g.Key, Title = d.Title, Body = d.Body, Comment = d.Comment, Tags = [.. d.Tags], Lines = [.. d.Lines], CreatedBy = "echo" };
                    d = (await writer.RewriteAsync(input, g.Key, half, ContentWriter.FixInstruction(left), ct)).Draft ?? d;
                }
                if ( (d.Body == draft.Body && d.Title == draft.Title && d.Comment == draft.Comment && d.Lines.SequenceEqual(draft.Lines))) continue;
                AddVersion(pack, g.Key, d.Title, d.Body, d.Comment, d.Tags, d.Lines, "echo", "self-fix", Now);
                changed[g.Key] = before;
            }
            if (changed.Count == 0) break;
            await RecheckAsync(pack, topic, ct, [.. changed.Keys], ownWork: true);
            corrected += changed.Sum(c => Math.Max(0, c.Value - Unsupported(pack, c.Key)));
        }
        pack.Status = Unsupported(pack, ContentChannel.LinkedIn) > 0 ? PackStatus.NeedsFixes : PackStatus.AwaitingApproval;
        if (corrected > 0) pack.Notes = [.. pack.Notes, $"Echo corrected {corrected} line{(corrected == 1 ? "" : "s")} itself after the review (see History)."];
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Reads the topic's sources in full if that hasn't happened yet (an older topic, one picked from the candidates, or merged cards).
    /// A topic picked below the limit is read once more: hours later there are often more reports. A weaker second result is not used.
    /// </summary>
    private async Task EnsureResearchAsync(Topic topic, CancellationToken ct)
    {
        int? before = topic.FactSheet is null ? null : topic.Trust ?? 0;
        if (before >= TrustScoring.DefaultMinTrust || !researcher.IsConfigured) return;
        var items = await db.TopicSources.AsNoTracking().Where(s => s.TopicId == topic.Id).Select(s => s.NewsItem!).ToListAsync(ct);
        var urls = items.OrderByDescending(i => i.MaxSourceWeight).SelectMany(i => new[] { i.Url }.Concat(i.AlsoUrls)).Concat(topic.Links).ToList();
        var result = await researcher.ResearchAsync(topic.Title, urls, ct);
        if (TopicResearcher.WorthSearching(result, TrustScoring.DefaultMinTrust)
            && (await researcher.FindReportsAsync([topic.Title], ct)).TryGetValue(0, out var more) && more.Count > 0)
        {
            var again = await researcher.ResearchAsync(topic.Title, [.. urls, .. more], ct);
            if (again.Trust.Score > result.Trust.Score || again.Sheet.Conflicts.Count > 0) result = again;
        }
        // A topic scored before GitHub projects were checked takes the new score, also when it is lower.
        var checkedNow = result.Sheet.Pages.Any(p => p.Repository is not null) && SheetOf(topic)?.Pages.Any(p => p.Repository is not null) == false;
        if (result.Trust.Score <= before && result.Sheet.Conflicts.Count == 0 && !checkedNow) return;
        db.TopicPages.RemoveRange(await db.TopicPages.Where(p => p.TopicId == topic.Id).ToListAsync(ct));
        TopicBuilder.Attach(topic, result, Now);
        db.TopicPages.AddRange(topic.Pages);
        await db.SaveChangesAsync(ct);
    }

    public static FactSheet? SheetOf(Topic topic)
    {
        if (string.IsNullOrEmpty(topic.FactSheet)) return null;
        try { return JsonSerializer.Deserialize<FactSheet>(topic.FactSheet, TopicResearcher.Json); }
        catch (JsonException) { return null; }
    }

    private async Task RecheckAsync(ContentPack pack, Topic topic, CancellationToken ct, ContentChannel[]? only = null, bool ownWork = false)
    {
        var now = Now;
        var sources = await EvidenceAsync(topic, ct);
        var ownFigures = SheetOf(topic)?.Verified.Where(f => f.SelfReported)
            .Select(f => $"{f.Text}{(f.SaidBy.Length > 0 ? $" (reported by {f.SaidBy})" : "")}").ToList() ?? [];
        var drafts = Current(pack).Where(d => only is null || only.Contains(d.Channel)).ToList();
        var result = await checker.CheckAsync(pack.Id, drafts, sources, now, ct, ownFigures, checkLinks: ownWork);
        var audience = await db.BrandProfiles.AsNoTracking().Where(p => p.WorkspaceId == pack.WorkspaceId).Select(p => p.Audience).SingleOrDefaultAsync(ct) ?? "";
        var review = await editor.ReviewAsync(pack.Id, topic.Title, SheetOf(topic)?.MainPoint, drafts, sources, audience, now, ct);
        // The same words may already be on the fact-check's list.
        result.Claims.AddRange(review.Problems.Where(p => !result.Claims.Any(c => c.Channel == p.Channel && c.Verdict == ClaimVerdict.Unsupported
            && (c.Text.Contains(p.Text, StringComparison.OrdinalIgnoreCase) || p.Text.Contains(c.Text, StringComparison.OrdinalIgnoreCase)))));
        var replaced = pack.Claims.Where(c => only is null || only.Contains(c.Channel)).ToList();
        db.Claims.RemoveRange(replaced);
        foreach (var c in replaced) pack.Claims.Remove(c);
        foreach (var c in result.Claims)
        {
            db.Claims.Add(c);
            if (!pack.Claims.Contains(c)) pack.Claims.Add(c);
        }
        pack.CheckedAt = now;
        pack.CheckedBy = result.CheckedBy + (review.Ran ? "+editor" : "");
        // A look at one draft says nothing new about the topic: the verdict on the whole pack stays.
        bool Stale(string n) => n.Contains("fact-check", StringComparison.OrdinalIgnoreCase)
            || (n.StartsWith(FinalEditor.NotePrefix, StringComparison.Ordinal) && (only is null || n == FinalEditor.NotRun));
        pack.Notes = [.. pack.Notes.Where(n => !Stale(n)), .. result.Notes, .. review.Notes.Where(n => only is null || n == FinalEditor.NotRun)];
        pack.UpdatedAt = now;
        // Day 8: approvals are per channel. A changed script, YouTube or Instagram text withdraws the Short's approval;
        // only a changed LinkedIn draft withdraws the LinkedIn approval and moves the pack's status.
        var linkedInTouched = only is null || only.Contains(ContentChannel.LinkedIn);
        if (only is null || only.Any(c => c != ContentChannel.LinkedIn))
        {
            pack.VideoApprovedAt = null;
            pack.VideoApprovedBy = null;
            pack.VideoApprovedVia = null;
            pack.VideoCompositionId = null;
        }
        var linkedInBad = pack.Claims.Any(c => c.Channel == ContentChannel.LinkedIn && c.Verdict == ClaimVerdict.Unsupported);
        if (linkedInTouched)
        {
            pack.Status = linkedInBad ? PackStatus.NeedsFixes : PackStatus.AwaitingApproval;
            pack.ApprovedAt = null;
            pack.ApprovedBy = null;
            pack.ApprovedVia = null;
            pack.StatusReason = null;
        }
        else if (pack.Status is PackStatus.NeedsFixes or PackStatus.AwaitingApproval)
            pack.Status = linkedInBad ? PackStatus.NeedsFixes : PackStatus.AwaitingApproval;
        await db.SaveChangesAsync(ct);
    }

    private void AddVersion(ContentPack pack, ContentChannel channel, string title, string body, string comment,
        IReadOnlyList<string> tags, IReadOnlyList<string> lines, string by, string origin, DateTime now)
    {
        var existing = pack.Drafts.Where(d => d.Channel == channel).ToList();
        foreach (var d in existing.Where(d => d.IsCurrent)) d.IsCurrent = false;
        var draft = new Draft
        {
            PackId = pack.Id, Channel = channel, Version = existing.Count == 0 ? 1 : existing.Max(d => d.Version) + 1, IsCurrent = true,
            Title = title, Body = body, Comment = comment, Tags = [.. tags], Lines = [.. lines], CreatedAt = now, CreatedBy = by, Origin = origin,
        };
        db.Drafts.Add(draft);
        if (!pack.Drafts.Contains(draft)) pack.Drafts.Add(draft);
    }

    private async Task<(string Text, IReadOnlyList<IReadOnlyList<InlineButton>>? Buttons)> TelegramViewAsync(ContentPack pack, string? warning, CancellationToken ct)
    {
        var workspace = await db.Workspaces.AsNoTracking().SingleAsync(w => w.Id == pack.WorkspaceId, ct);
        var topic = await db.Topics.AsNoTracking().SingleAsync(t => t.Id == pack.TopicId, ct);
        var topicTitle = topic.Title;
        var check = await CheckAsync(pack, workspace, ct);
        string? footer = null;
        var held = check.Decision == PublishDecision.Blocked ? check.Reason : await HoldReasonAsync(pack, ct);
        string? slot = null;
        bool? video = VideoTextProblem(pack) is null ? SuggestsShort(pack) : null;
        if (held is not null) check = check with { Reason = check.Decision == PublishDecision.Blocked ? held : "in the Studio only. Echo advises against this one, for the reasons above." };
        else if (check.Decision == PublishDecision.Publish)
        {
            slot = TopicCards.WhenText(await PostingSlots.NextAsync(db, workspace, [ContentChannel.LinkedIn], options.Value.LinkedInAt, Now, pack.Id, ct), workspace.Timezone);
            check = check with { Reason = $"LinkedIn on {slot}{(!SuggestsShort(pack) ? "" : video == true ? ", and Echo makes the video for you to approve" : ". No video yet: a line in its texts needs a fix in the Studio first")}." };
        }
        IReadOnlyList<IReadOnlyList<InlineButton>>? buttons = PackCards.Buttons(pack.Id, held is null, slot, video);
        switch (pack.Status)
        {
            case PackStatus.Published:
                var url = await db.Publications.Where(p => p.PackId == pack.Id && p.Succeeded && p.Channel == ContentChannel.LinkedIn).Select(p => p.Url).FirstOrDefaultAsync(ct) ?? "";
                footer = PackCards.PublishedLine(url, TopicCards.Local(Now, workspace.Timezone));
                buttons = null;
                break;
            case PackStatus.ReadyToPublish:
                footer = PackCards.ReadyLine(pack.StatusReason ?? check.Reason);
                buttons = pack.StatusReason?.StartsWith(ScheduledPrefix, StringComparison.Ordinal) == true ? PackCards.TextUndo(pack.Id) : null;
                break;
            case PackStatus.Discarded:
                footer = "🗑 <b>Discarded.</b> Nothing was posted.";
                buttons = PackCards.BringBack(pack.Id);
                break;
            case PackStatus.PublishFailed:
                footer = PackCards.FailedLine(pack.StatusReason ?? "unknown error");
                break;
            case PackStatus.Writing or PackStatus.Publishing:
                buttons = null;
                break;
        }
        var text = PackCards.Message(workspace.Name, topicTitle, Current(pack, ContentChannel.LinkedIn),
            pack.Claims.Where(c => c.Channel == ContentChannel.LinkedIn).ToList(), check, pack.Status, footer, warning, WebLink(pack),
            footer is null ? await SignalAsync(pack, topic, ct) : null);
        return (text, buttons);
    }

    /// <summary>
    /// The one thing a busy owner has to look at: ready when every claim in all four drafts is backed and the topic's trust score
    /// reaches the workspace's limit; otherwise the exact lines and reasons.
    /// </summary>
    public async Task<PackSignal> SignalAsync(ContentPack pack, Topic topic, CancellationToken ct)
    {
        var min = await db.TopicSettings.AsNoTracking().Where(s => s.WorkspaceId == pack.WorkspaceId).Select(s => (int?)s.MinTrust).SingleOrDefaultAsync(ct)
            ?? TrustScoring.DefaultMinTrust;
        var reasons = new List<string>();
        if (topic.Trust is null) reasons.Add("The sources were not read in full, so only their summaries were checked.");
        else if (topic.Trust < min) reasons.Add($"Trust {topic.Trust} is below your limit of {min}: {WeakestPart(topic)}");
        if (SheetOf(topic) is { Conflicts.Count: > 0 } sheet) reasons.Add($"The sources disagree: {sheet.Conflicts[0]}");
        if (pack.CheckedBy == "numbers") reasons.Add("Only the numbers were checked, because Gemini did not answer.");
        reasons.AddRange(pack.Notes.Where(n => n == FinalEditor.NotRun || n.StartsWith(FinalEditor.NotWorth, StringComparison.Ordinal)
            || n.StartsWith(FactChecker.NothingListed, StringComparison.Ordinal)));
        // For a story that suits LinkedIn only, the texts of a video nobody will make are not the owner's problem. A video still needs them clean.
        var linkedInOnly = pack.Notes.Any(n => n.StartsWith(FinalEditor.ShortNote + "No", StringComparison.Ordinal));
        foreach (var c in pack.Claims.Where(c => c.Verdict == ClaimVerdict.Unsupported && (!linkedInOnly || c.Channel == ContentChannel.LinkedIn)).OrderBy(c => c.Channel))
            reasons.Add($"{ChannelName(c.Channel)}: \"{(c.Text.Length > 110 ? c.Text[..109] + "…" : c.Text)}\" — {c.Reason}");
        return new PackSignal(reasons.Count == 0, topic.Trust, reasons);
    }

    /// <summary>Did the final editor say that this topic also suits a Short?</summary>
    public static bool SuggestsShort(ContentPack pack) => pack.Notes.Any(n => n.StartsWith(FinalEditor.ShortNote + "Yes", StringComparison.Ordinal));

    /// <summary>Why a tap on the phone may not publish this pack (Echo advises against it), or null.</summary>
    public async Task<string?> HoldReasonAsync(ContentPack pack, CancellationToken ct)
    {
        var advised = pack.Notes.Any(n => n == FinalEditor.NotRun || n.StartsWith(FinalEditor.NotWorth, StringComparison.Ordinal));
        var trust = await db.Topics.AsNoTracking().Where(t => t.Id == pack.TopicId).Select(t => t.Trust).SingleAsync(ct);
        var min = await db.TopicSettings.AsNoTracking().Where(s => s.WorkspaceId == pack.WorkspaceId).Select(s => (int?)s.MinTrust).SingleOrDefaultAsync(ct) ?? TrustScoring.DefaultMinTrust;
        return advised || trust < min ? "Not published: Echo advises against this one. Read why in the Studio; you can still approve it there." : null;
    }

    private static string WeakestPart(Topic topic)
    {
        try
        {
            var parts = JsonSerializer.Deserialize<List<Core.Topics.ScorePart>>(topic.TrustBreakdown, TopicBuilder.Json) ?? [];
            return parts.OrderByDescending(p => p.Max - p.Points).FirstOrDefault()?.Reason ?? "see the topic card";
        }
        catch (JsonException) { return "see the topic card"; }
    }

    private static string ChannelName(ContentChannel c) => c switch
    {
        ContentChannel.LinkedIn => "LinkedIn", ContentChannel.Script => "Short script", ContentChannel.YouTube => "YouTube", _ => "Instagram",
    };

    private static string Locked(PackStatus s) => s switch
    {
        PackStatus.Writing => "Echo is still writing this pack.",
        PackStatus.Publishing => "Publishing is under way.",
        PackStatus.Published => "This pack is already published; it can't be changed.",
        PackStatus.Failed => "The writer failed on this pack: regenerate it.",
        PackStatus.Discarded => "This draft was discarded: bring it back first.",
        PackStatus.NeedsFixes => "Some claims have no source: fix them first.",
        _ => "This pack can't be changed now.",
    };
}
