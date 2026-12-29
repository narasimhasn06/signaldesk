using Microsoft.EntityFrameworkCore;
using SignalDesk.Core.Domain;
using SignalDesk.Core.Echo;
using SignalDesk.Infrastructure.Persistence;

namespace SignalDesk.Infrastructure.Content;

/// <summary>The next free day for a channel: at most one post a day per workspace, at a fixed local time.</summary>
public static class PostingSlots
{
    /// <summary>A slot this close is left alone: the owner needs a moment to change their mind.</summary>
    public static readonly TimeSpan Lead = TimeSpan.FromMinutes(10);
    private const int DaysAhead = 30;

    public static async Task<DateTime> NextAsync(SignalDeskDbContext db, Workspace w, ContentChannel[] channels, string at, DateTime nowUtc, Guid? pack, CancellationToken ct)
    {
        if (!LocalTime.TryTime(at, out var time)) time = new TimeOnly(12, 0);
        var today = DateOnly.FromDateTime(LocalTime.ToLocal(nowUtc, w.Timezone));
        var (from, to) = LocalTime.Range(today, DaysAhead, w.Timezone);
        var taken = await db.Publications.AsNoTracking().Where(p => p.WorkspaceId == w.Id && p.Succeeded && channels.Contains(p.Channel) && p.CreatedAt >= from)
            .Select(p => p.CreatedAt).ToListAsync(ct);
        taken.AddRange(await db.ScheduledPosts.AsNoTracking().Where(s => s.WorkspaceId == w.Id && channels.Contains(s.Channel) && (pack == null || s.PackId != pack)
            && (s.Status == ScheduleStatus.Scheduled || s.Status == ScheduleStatus.Publishing) && s.DueAt >= from && s.DueAt < to).Select(s => s.DueAt).ToListAsync(ct));
        var days = taken.Select(t => DateOnly.FromDateTime(LocalTime.ToLocal(t, w.Timezone))).ToHashSet();
        for (var i = 0; ; i++)
        {
            var day = today.AddDays(i);
            var slot = LocalTime.ToUtc(day, time, w.Timezone);
            if (i >= DaysAhead || (!days.Contains(day) && slot >= nowUtc + Lead)) return slot;
        }
    }
}
