namespace SignalDesk.Infrastructure.Seed;

/// <summary>Seed settings. Passwords come from .env (Seed__*), never from code.</summary>
public sealed class SeedOptions
{
    public const string Section = "Seed";
    public bool DemoData { get; set; }
    public string OwnerPassword { get; set; } = "";
    public string EditorPassword { get; set; } = "";
    public string ViewerPassword { get; set; } = "";
    public string DemoPassword { get; set; } = "";
}
