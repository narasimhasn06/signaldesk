using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;
using SignalDesk.Core.Domain;
using SignalDesk.Core.Media;
using SignalDesk.Infrastructure.Activity;
using SignalDesk.Infrastructure.Persistence;
using SignalDesk.Infrastructure.Radar;

namespace SignalDesk.Infrastructure.Workspaces;

public sealed record WorkspaceInput(string? Name, string? Language, string? AccentColor, bool? NewsShift);
public sealed record WorkspaceResult(Workspace? Workspace, Dictionary<string, string[]> Errors, string? Refused = null);

/// <summary>Day 13: one workspace per channel brand. The owner adds one in Settings; only its owner sees it.</summary>
public sealed class WorkspaceService(SignalDeskDbContext db, IActivityLogger activity, TimeProvider clock)
{
    public const int MaxOwned = 12;
    private static readonly string[] Languages = ["en", "hi", "kn"];
    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    /// <summary>Only someone who already owns a real workspace adds more: never the public demo login, an editor or a viewer.</summary>
    public async Task<bool> MayAddAsync(Guid userId, CancellationToken ct) =>
        await db.Users.AnyAsync(u => u.Id == userId && !u.IsDemo, ct)
        && await db.WorkspaceMembers.AnyAsync(m => m.UserId == userId && m.Role == Role.Owner && m.Workspace!.Kind == WorkspaceKind.Real, ct);

    public async Task<WorkspaceResult> AddAsync(Guid userId, WorkspaceInput input, string? requestId, CancellationToken ct)
    {
        var name = Clean(input.Name) ?? "";
        var errors = Check(name, input);
        if (errors.Count > 0) return new(null, errors);
        var mine = await db.WorkspaceMembers.Where(m => m.UserId == userId && m.Role == Role.Owner).Select(m => m.Workspace!.Name).ToListAsync(ct);
        if (mine.Count >= MaxOwned) return new(null, [], $"You already have {mine.Count} workspaces, which is the limit.");
        if (mine.Any(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase))) return new(null, new() { ["name"] = ["You already have a workspace with this name."] });

        var now = Now;
        var w = new Workspace
        {
            Slug = await FreeSlugAsync(name, ct), Name = name, Kind = WorkspaceKind.Real, PermissionLevel = PermissionLevel.L2, NewsShift = input.NewsShift == true, CreatedAt = now,
            BrandProfile = new BrandProfile { ShortLanguage = input.Language ?? "en", Languages = [input.Language ?? "en"], AccentColor = ComposeRules.NormaliseHex(input.AccentColor) ?? "#0F766E", UpdatedAt = now },
        };
        w.Members.Add(new WorkspaceMember { WorkspaceId = w.Id, UserId = userId, Role = Role.Owner, CreatedAt = now });
        db.Workspaces.Add(w);
        await db.SaveChangesAsync(ct);
        if (w.NewsShift) await PrepareNewsAsync(w.Id, ct);
        await activity.LogAsync(w.Id, userId.ToString(), ActivityActions.WorkspaceAdded, new { name, w.NewsShift }, requestId, ct);
        return new(w, []);
    }

    /// <summary>Changes what is given; null stays as it is.</summary>
    public async Task<WorkspaceResult> ChangeAsync(Workspace w, WorkspaceInput input, string actor, string? requestId, CancellationToken ct)
    {
        var name = Clean(input.Name) ?? w.Name;
        var errors = Check(name, input);
        if (errors.Count > 0) return new(null, errors);
        var profile = await db.BrandProfiles.SingleOrDefaultAsync(p => p.WorkspaceId == w.Id, ct);
        if (profile is null) db.BrandProfiles.Add(profile = new BrandProfile { WorkspaceId = w.Id, UpdatedAt = Now });
        w.Name = name;
        if (input.Language is { } language) profile.ShortLanguage = language;
        if (ComposeRules.NormaliseHex(input.AccentColor) is { } color) profile.AccentColor = color;
        w.NewsShift = input.NewsShift ?? w.NewsShift;
        await db.SaveChangesAsync(ct);
        if (w.NewsShift) await PrepareNewsAsync(w.Id, ct);
        await activity.LogAsync(w.Id, actor, ActivityActions.WorkspaceChanged, new { name, w.NewsShift }, requestId, ct);
        return new(w, []);
    }

    /// <summary>The default news sources and scoring, for a workspace that has none yet. Its cards stay off Telegram until the owner turns them on.</summary>
    private async Task PrepareNewsAsync(Guid id, CancellationToken ct)
    {
        if (!await db.Sources.AnyAsync(s => s.WorkspaceId == id, ct)) db.Sources.AddRange(SourceCatalog.For(id, Now));
        if (!await db.TopicSettings.AnyAsync(s => s.WorkspaceId == id, ct))
            db.TopicSettings.Add(new TopicSettings { WorkspaceId = id, UpdatedAt = Now, SendToTelegram = false, FocusKeywords = ["ai", "agents", "llm", "open source", "tools"] });
        await db.SaveChangesAsync(ct);
    }

    private static string? Clean(string? s) => s is null ? null : string.Join(' ', s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static Dictionary<string, string[]> Check(string name, WorkspaceInput input)
    {
        var errors = new Dictionary<string, string[]>();
        if (name.Length is < 2 or > 60) errors["name"] = ["Use 2 to 60 characters."];
        if (input.Language is { } l && !Languages.Contains(l)) errors["language"] = ["Choose English, Hindi or Kannada."];
        if (input.AccentColor is not null && ComposeRules.NormaliseHex(input.AccentColor) is null) errors["accentColor"] = ["Use a colour like #0F766E."];
        return errors;
    }

    private async Task<string> FreeSlugAsync(string name, CancellationToken ct)
    {
        var slug = Slug(name);
        var taken = (await db.Workspaces.Where(w => w.Slug.StartsWith(slug)).Select(w => w.Slug).ToListAsync(ct)).ToHashSet();
        if (!taken.Contains(slug)) return slug;
        for (var i = 2; ; i++) if (!taken.Contains($"{slug}-{i}")) return $"{slug}-{i}";
    }

    /// <summary>"Yester Oops!" → "yester-oops". A name without Latin letters gets "channel".</summary>
    public static string Slug(string name)
    {
        var s = new StringBuilder();
        foreach (var c in name.Normalize(NormalizationForm.FormD))
        {
            if (char.IsAsciiLetterOrDigit(c)) s.Append(char.ToLowerInvariant(c));
            else if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark && s.Length > 0 && s[^1] != '-') s.Append('-');
        }
        var slug = s.ToString().Trim('-');
        if (slug.Length > 50) slug = slug[..50].Trim('-');
        return slug.Length >= 2 ? slug : "channel";
    }
}
