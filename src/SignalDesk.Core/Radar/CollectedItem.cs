using SignalDesk.Core.Domain;

namespace SignalDesk.Core.Radar;

/// <summary>One story as a collector returns it, before filters and the duplicate check.</summary>
public sealed record CollectedItem(string Title, string? Summary, string Url, DateTime? PublishedAt)
{
    /// <summary>Set by the shift runner from the source that returned it.</summary>
    public string SourceName { get; init; } = "";
    public int SourceWeight { get; init; } = 3;
    public SourceKind SourceKind { get; init; }
}
