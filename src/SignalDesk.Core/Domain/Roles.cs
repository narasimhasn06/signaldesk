namespace SignalDesk.Core.Domain;

public static class RoleRules
{
    public static bool CanEditBrand(Role role) => role is Role.Owner or Role.Editor;
    public static bool CanSeeActivity(Role role) => role is Role.Owner;
    public static bool CanSendTestEmail(Role role) => role is Role.Owner;
}
