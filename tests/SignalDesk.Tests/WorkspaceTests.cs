using Microsoft.Extensions.DependencyInjection;
using System.Net;
using System.Net.Http.Json;
using SignalDesk.Infrastructure.Seed;

namespace SignalDesk.Tests;

[Collection(ApiCollection.Name)]
public class WorkspaceTests(ApiFactory factory)
{
    public sealed record WorkspaceBody(Guid Id, string Slug, string Name, string Kind, string Role, string PermissionLevel, string Timezone);
    public sealed record MeBody(Guid Id, string Email, string Name, bool IsDemo, List<WorkspaceBody> Workspaces);
    public sealed record ProfileBody(string Voice, string Audience, int ToneFormal, int ToneTechnical, int ToneOpinion,
        List<string> BannedWords, List<string> DefaultHashtags, List<string> Languages, DateTime UpdatedAt, bool CanEdit);
    public sealed record ActivityBody(long Id, string Actor, string Action, string Details, string? RequestId, DateTime CreatedAt);

    private static object ProfileInput(string voice = "Practical and direct", int technical = 60, string[]? tags = null) => new
    {
        voice, audience = "Founders", toneFormal = 40, toneTechnical = technical, toneOpinion = 50,
        bannedWords = new[] { "hype" }, defaultHashtags = tags ?? ["#AI"], languages = new[] { "en" },
    };

    [Fact]
    public async Task Owner_sees_all_three_workspaces_as_owner()
    {
        var me = await (await factory.SignedInClientAsync(DemoSeeder.OwnerEmail)).GetFromJsonAsync<MeBody>("/api/me");
        Assert.Equal(
            new[] { DemoSeeder.Dhruvika, DemoSeeder.KoduLabs, DemoSeeder.NarasimhaSn },
            me!.Workspaces.Select(w => w.Slug).Order().ToArray());
        Assert.All(me.Workspaces, w => Assert.Equal("Owner", w.Role));
        Assert.Equal("L1", me.Workspaces.Single(w => w.Slug == DemoSeeder.KoduLabs).PermissionLevel);
    }

    [Fact]
    public async Task Demo_viewer_never_sees_the_real_workspace()
    {
        var me = await (await factory.SignedInClientAsync(DemoSeeder.DemoEmail)).GetFromJsonAsync<MeBody>("/api/me");
        Assert.True(me!.IsDemo);
        Assert.DoesNotContain(me.Workspaces, w => w.Slug == DemoSeeder.NarasimhaSn);
        Assert.All(me.Workspaces, w => Assert.Equal("Viewer", w.Role));
        Assert.Equal(2, me.Workspaces.Count);
    }

    [Fact]
    public async Task Editor_sees_only_dhruvika()
    {
        var list = await (await factory.SignedInClientAsync(DemoSeeder.EditorEmail)).GetFromJsonAsync<List<WorkspaceBody>>("/api/workspaces");
        Assert.Equal(DemoSeeder.Dhruvika, Assert.Single(list!).Slug);
    }

    [Fact]
    public async Task Members_can_read_the_brand_profile()
    {
        var p = await (await factory.SignedInClientAsync(DemoSeeder.DemoEmail))
            .GetFromJsonAsync<ProfileBody>($"/api/workspaces/{DemoSeeder.KoduLabs}/brand-profile");
        Assert.False(p!.CanEdit);
        Assert.Equal(new[] { "en", "kn", "hi" }, p.Languages);
    }

    [Fact]
    public async Task Non_members_get_404_not_403()
    {
        var client = await factory.SignedInClientAsync(DemoSeeder.DemoEmail);
        Assert.Equal(HttpStatusCode.NotFound,
            (await client.GetAsync($"/api/workspaces/{DemoSeeder.NarasimhaSn}/brand-profile")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await client.GetAsync("/api/workspaces/no-such-workspace/brand-profile")).StatusCode);
    }

    [Fact]
    public async Task Viewer_cannot_save_the_brand_profile()
    {
        var client = await factory.SignedInClientAsync(DemoSeeder.ViewerEmail);
        var res = await client.PutAsJsonAsync($"/api/workspaces/{DemoSeeder.KoduLabs}/brand-profile", ProfileInput());
        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
    }

    [Fact]
    public async Task Editor_saves_and_the_change_is_kept_and_logged()
    {
        var client = await factory.SignedInClientAsync(DemoSeeder.EditorEmail);
        var url = $"/api/workspaces/{DemoSeeder.Dhruvika}/brand-profile";
        var res = await client.PutAsJsonAsync(url, ProfileInput(voice: "  Saved by the editor test  ", technical: 77));
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);

        var reloaded = await client.GetFromJsonAsync<ProfileBody>(url);
        Assert.Equal("Saved by the editor test", reloaded!.Voice);
        Assert.Equal(77, reloaded.ToneTechnical);
        Assert.True(reloaded.CanEdit);

        var owner = await factory.SignedInClientAsync(DemoSeeder.OwnerEmail);
        var log = await owner.GetFromJsonAsync<List<ActivityBody>>($"/api/workspaces/{DemoSeeder.Dhruvika}/activity");
        Assert.Contains(log!, a => a.Action == "brand_profile.saved");
        Assert.Contains(log!, a => a.Action == "auth.login");
    }

    [Fact]
    public async Task Invalid_profile_gets_400_with_field_errors()
    {
        var client = await factory.SignedInClientAsync(DemoSeeder.OwnerEmail);
        var res = await client.PutAsJsonAsync($"/api/workspaces/{DemoSeeder.KoduLabs}/brand-profile",
            ProfileInput(voice: "", tags: ["no-hash"]));
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        var body = await res.Content.ReadAsStringAsync();
        Assert.Contains("voice", body);
        Assert.Contains("defaultHashtags", body);
    }

    [Fact]
    public async Task Only_the_owner_sees_the_activity_log()
    {
        var editor = await factory.SignedInClientAsync(DemoSeeder.EditorEmail);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await editor.GetAsync($"/api/workspaces/{DemoSeeder.Dhruvika}/activity")).StatusCode);
    }

    [Fact]
    public async Task Test_email_failure_is_a_clean_502()
    {
        var owner = await factory.SignedInClientAsync(DemoSeeder.OwnerEmail);
        var res = await owner.PostAsync($"/api/workspaces/{DemoSeeder.Dhruvika}/test-email", null);
        Assert.Equal(HttpStatusCode.BadGateway, res.StatusCode);   // tests point SMTP at a closed port
        Assert.Contains("Mailpit", await res.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Seeding_twice_changes_nothing()
    {
        using var scope = factory.Services.CreateScope();
        var seeder = scope.ServiceProvider.GetRequiredService<DemoSeeder>();
        await seeder.RunAsync();
        var owner = await factory.SignedInClientAsync(DemoSeeder.OwnerEmail);
        var me = await owner.GetFromJsonAsync<MeBody>("/api/me");
        Assert.Equal(3, me!.Workspaces.Count);
    }
}
