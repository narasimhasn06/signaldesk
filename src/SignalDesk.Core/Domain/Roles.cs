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
    /// <summary>Day 5: edit drafts and regenerate a pack.</summary>
    public static bool CanEditDrafts(Role role) => role is Role.Owner or Role.Editor;
    /// <summary>Approving can publish under the owner's name, so only the owner may.</summary>
    public static bool CanApprove(Role role) => role is Role.Owner;
    public static bool CanConnectChannels(Role role) => role is Role.Owner;
    public static bool CanEditContentSettings(Role role) => role is Role.Owner;
    /// <summary>Day 13: add videos and edit their cards. Approving stays with the owner.</summary>
    public static bool CanEditUploads(Role role) => role is Role.Owner or Role.Editor;
    /// <summary>Day 6: a render spends ElevenLabs credits, so only the owner starts one.</summary>
    public static bool CanRender(Role role) => role is Role.Owner;
    /// <summary>Day 11: pause or resume Echo, its permission level and its reports.</summary>
    public static bool CanManageEcho(Role role) => role is Role.Owner;
    /// <summary>Day 12: read the numbers now, type LinkedIn's in, and the learning switch.</summary>
    public static bool CanManageMetrics(Role role) => role is Role.Owner;
    /// <summary>Voice, presenter clips and pronunciations: owner and editors.</summary>
    public static bool CanEditPresenter(Role role) => role is Role.Owner or Role.Editor;
}
