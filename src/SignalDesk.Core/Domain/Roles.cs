namespace SignalDesk.Core.Domain;

public static class RoleRules
{
    public static bool CanEditBrand(Role role) => role is Role.Owner or Role.Editor;
    public static bool CanSeeActivity(Role role) => role is Role.Owner;
    public static bool CanSendTestEmail(Role role) => role is Role.Owner;
    /// <summary>Starting a shift calls paid services (Gemini), so only the owner may.</summary>
    public static bool CanRunShift(Role role) => role is Role.Owner;
    public static bool CanEditSources(Role role) => role is Role.Owner;
    /// <summary>Pick, skip or combine topics: the owner and editors (Telegram is owner-only).</summary>
    public static bool CanDecideTopics(Role role) => role is Role.Owner or Role.Editor;
    public static bool CanEditTopicSettings(Role role) => role is Role.Owner;
}
