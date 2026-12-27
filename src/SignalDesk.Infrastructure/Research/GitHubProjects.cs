using System.Text.Json;
using SignalDesk.Core.Trust;

namespace SignalDesk.Infrastructure.Research;

public static class GitHubProjects
{
    /// <summary>One project as GitHub's API describes it; null when the name or the date is missing.</summary>
    public static RepositoryFacts? Read(JsonElement r)
    {
        if (r.ValueKind != JsonValueKind.Object || !r.TryGetProperty("full_name", out var n) || n.GetString() is not { Length: > 0 } name) return null;
        if (!r.TryGetProperty("created_at", out var c) || c.ValueKind != JsonValueKind.String || !c.TryGetDateTime(out var created)) return null;
        int? Number(string key) => r.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var x) ? x : null;
        return new RepositoryFacts(name, created.ToUniversalTime(), Number("stargazers_count") ?? 0, Number("size"),
            r.TryGetProperty("fork", out var f) && f.ValueKind == JsonValueKind.True);
    }
}
