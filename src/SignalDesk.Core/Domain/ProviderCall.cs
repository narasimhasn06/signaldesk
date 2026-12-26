namespace SignalDesk.Core.Domain;

/// <summary>Day 12: one call to an outside service, for the activity page. Never holds keys, queries or content.</summary>
public sealed class ProviderCall
{
    public long Id { get; set; }
    public DateTime At { get; set; }
    public required string Provider { get; set; }
    public required string Method { get; set; }
    /// <summary>Host and path without the query; for Telegram only the method's name (its address holds the bot token).</summary>
    public string Target { get; set; } = "";
    /// <summary>The HTTP status; null when no answer came.</summary>
    public int? Status { get; set; }
    public int Milliseconds { get; set; }
    /// <summary>More than 1 when SignalDesk tried again.</summary>
    public int Attempts { get; set; } = 1;
    public string? Error { get; set; }
    public string? RequestId { get; set; }
}
