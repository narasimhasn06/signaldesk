using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SignalDesk.Core.Domain;
using SignalDesk.Core.Echo;
using SignalDesk.Infrastructure.Activity;
using SignalDesk.Infrastructure.Content;
using SignalDesk.Infrastructure.Persistence;
using SignalDesk.Infrastructure.Telegram;

namespace SignalDesk.Infrastructure.Echo;

/// <summary>
/// Day 11: permission L3. After Echo has written a pack for a topic the owner picked, a low-risk LinkedIn post (AutoPostRules) is
/// scheduled without asking, half an hour ahead, with a Telegram message saying how to stop it. Every other pack waits for approval.
/// </summary>
public sealed class AutoPoster(SignalDeskDbContext db, EchoDesk desk, ContentPackService packs, ScheduleService schedules, TelegramClient telegram,
    IActivityLogger activity, TimeProvider clock, ILogger<AutoPoster> log)
{
    public async Task<string?> TryAsync(ContentPack pack, CancellationToken ct)
    {
        var w = await db.Workspaces.AsNoTracking().SingleAsync(x => x.Id == pack.WorkspaceId, ct);
        if (w.PermissionLevel != PermissionLevel.L3 || pack.Status is not (PackStatus.AwaitingApproval or PackStatus.NeedsFixes)) return null;
        var topic = await db.Topics.AsNoTracking().SingleAsync(t => t.Id == pack.TopicId, ct);
        var settings = await desk.SettingsAsync(w.Id, ct);
        var due = AutoPostRules.DueLocal(LocalTime.ToLocal(clock.GetUtcNow().UtcDateTime, w.Timezone));
        var (a, b) = LocalTime.Range(DateOnly.FromDateTime(due), 1, w.Timezone);
        var other = await db.Publications.AnyAsync(p => p.WorkspaceId == w.Id && p.Channel == ContentChannel.LinkedIn && p.Succeeded && p.CreatedAt >= a && p.CreatedAt < b, ct)
            || await db.ScheduledPosts.AnyAsync(s => s.WorkspaceId == w.Id && s.Channel == ContentChannel.LinkedIn && s.Status == ScheduleStatus.Scheduled && s.DueAt >= a && s.DueAt < b, ct);
        var signal = await packs.SignalAsync(pack, topic, ct);
        var why = AutoPostRules.WhyNot(new(w.Kind, w.PermissionLevel, w.PausedAt is not null, signal.Ready, pack.WrittenBy, pack.CheckedBy, topic.Trust,
            $"{topic.Title} {topic.WhatHappened}", settings.AutoPostTopics, other));
        if (why is null)
        {
            var at = LocalTime.ToUtc(due, w.Timezone);
            var r = await schedules.ScheduleAsync(pack, new ScheduleRequest("linkedin", at, null, null), "echo", null, ct);
            if (r.Ok)
            {
                await activity.LogAsync(w.Id, "echo", ActivityActions.EchoAutoPost, new { packId = pack.Id, at }, null, ct);
                await TellAsync($"🤖 <b>Echo will post this on LinkedIn at {due:HH:mm}</b>{(due.Date > LocalTime.ToLocal(clock.GetUtcNow().UtcDateTime, w.Timezone).Date ? " tomorrow" : "")}\n<i>{WebUtility.HtmlEncode(topic.Title)}</i>\n"
                    + $"Every claim is backed and the topic is on your list. To stop it, open the pack and choose Cancel schedule: {WebUtility.HtmlEncode(packs.WebLink(pack))}", ct);
                return null;
            }
            why = r.Message;
        }
        pack.Notes = [.. pack.Notes, $"Echo didn't post this by itself: {why}."];
        await db.SaveChangesAsync(ct);
        await activity.LogAsync(w.Id, "echo", ActivityActions.EchoAutoPostSkipped, new { packId = pack.Id, why }, null, ct);
        return why;
    }

    private async Task TellAsync(string text, CancellationToken ct)
    {
        if (!telegram.IsConfigured) return;
        try { await telegram.SendMessageAsync(telegram.OwnerChatId, text, null, ct); }
        catch (HttpRequestException ex) { log.LogWarning("Auto-post note not sent: {Message}", ex.Message); }
    }
}
