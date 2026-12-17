using SignalDesk.Infrastructure.Persistence;

namespace SignalDesk.Tests;

public class SnakeCaseTests
{
    [Theory]
    [InlineData("ToneFormal", "tone_formal")]
    [InlineData("Id", "id")]
    [InlineData("WorkspaceId", "workspace_id")]
    [InlineData("PK_brand_profiles", "pk_brand_profiles")]
    [InlineData("IX_workspace_members_UserId", "ix_workspace_members_user_id")]
    [InlineData("LastLoginAt", "last_login_at")]
    public void Converts_names(string input, string expected) => Assert.Equal(expected, SnakeCase.Convert(input));
}
