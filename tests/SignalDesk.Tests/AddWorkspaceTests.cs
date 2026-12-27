using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Web;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SignalDesk.Core.Domain;
using SignalDesk.Infrastructure.Channels;
using SignalDesk.Infrastructure.Content;
using SignalDesk.Infrastructure.Persistence;
using SignalDesk.Infrastructure.Seed;
using SignalDesk.Infrastructure.Workspaces;

namespace SignalDesk.Tests;

/// <summary>Day 13 Part B: the owner adds a workspace for another channel, with its own YouTube and Instagram accounts.</summary>
[Collection(ApiCollection.Name)]
public class AddWorkspaceTests(ApiFactory factory)
{
    private sealed record WsLite(string Slug, string Name, string Kind, string Role, bool NewsShift, string AccentColor, string Language);
    private sealed record MeLite(List<WsLite> Workspaces, bool CanAddWorkspace);
    private sealed record Choice(string Id, string Name, string? TakenBy);

    private async Task<T> InAsync<T>(Func<IServiceProvider, Task<T>> work)
    {
        using var scope = factory.Services.CreateScope();
        return await work(scope.ServiceProvider);
    }
    private Task<T> DbAsync<T>(Func<SignalDeskDbContext, Task<T>> work) => InAsync(s => work(s.GetRequiredService<SignalDeskDbContext>()));

    private static async Task<string> DetailAsync(HttpResponseMessage res) => (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("detail").GetString()!;

    private static async Task<string> AddAsync(HttpClient owner, string name, bool news = false)
    {
        var res = await owner.PostAsJsonAsync("/api/workspaces", new { name, language = "en", accentColor = "#f97316", newsShift = news });
        Assert.True(res.IsSuccessStatusCode, await res.Content.ReadAsStringAsync());
        return (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("slug").GetString()!;
    }

    private async Task<string> ConnectYouTubeAsync(HttpClient owner, string slug)
    {
        var start = await owner.PostAsync($"/api/workspaces/{slug}/channels/youtube/connect", null);
        Assert.True(start.IsSuccessStatusCode, await start.Content.ReadAsStringAsync());
        var state = HttpUtility.ParseQueryString(new Uri((await start.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("url").GetString()!).Query)["state"]!;
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        client.DefaultRequestHeaders.Authorization = owner.DefaultRequestHeaders.Authorization;
        return (await client.GetAsync($"/api/channels/youtube/callback?code={FakeYouTube.Code}&state={Uri.EscapeDataString(state)}")).Headers.Location!.ToString();
    }

    [Fact]
    public void Names_become_addresses()
    {
        Assert.Equal(("yester-oops", "cafe-no-1", "channel"), (WorkspaceService.Slug(" Yester Oops! "), WorkspaceService.Slug("Café no. 1"), WorkspaceService.Slug("ಕನ್ನಡ")));
    }

    [Fact]
    public async Task The_owner_adds_a_workspace_without_news_and_only_the_owner_sees_it()
    {
        var owner = await factory.SignedInClientAsync(DemoSeeder.OwnerEmail);
        Assert.True((await owner.GetFromJsonAsync<MeLite>("/api/me"))!.CanAddWorkspace);
        foreach (var email in new[] { DemoSeeder.EditorEmail, DemoSeeder.ViewerEmail })
        {
            var other = await factory.SignedInClientAsync(email);
            Assert.False((await other.GetFromJsonAsync<MeLite>("/api/me"))!.CanAddWorkspace);
            Assert.Equal(HttpStatusCode.Forbidden, (await other.PostAsJsonAsync("/api/workspaces", new { name = "Mine" })).StatusCode);
        }
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsJsonAsync("/api/workspaces", new { name = "X" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsJsonAsync("/api/workspaces", new { name = "Fine", language = "fr" })).StatusCode);

        var slug = await AddAsync(owner, "Funny History");
        Assert.Equal("funny-history", slug);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsJsonAsync("/api/workspaces", new { name = "funny history" })).StatusCode);
        var w = (await owner.GetFromJsonAsync<MeLite>("/api/me"))!.Workspaces.Single(x => x.Slug == slug);
        Assert.Equal(("Funny History", "Real", "Owner", false, "#F97316", "en"), (w.Name, w.Kind, w.Role, w.NewsShift, w.AccentColor, w.Language));
        var viewer = await factory.SignedInClientAsync(DemoSeeder.ViewerEmail);
        Assert.Equal(HttpStatusCode.NotFound, (await viewer.GetAsync($"/api/workspaces/{slug}/uploads")).StatusCode);

        // No news, also after a restart; the pages it does have work.
        await InAsync(async s => { await s.GetRequiredService<DemoSeeder>().RunAsync(); return 0; });
        var id = await DbAsync(db => db.Workspaces.Where(x => x.Slug == slug).Select(x => x.Id).SingleAsync());
        Assert.False(await DbAsync(db => db.Sources.AnyAsync(x => x.WorkspaceId == id) ));
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsync($"/api/workspaces/{slug}/shifts", null)).StatusCode);
        foreach (var page in new[] { "uploads", "calendar", "metrics?days=30", "channels", "brand-profile", "activity" })
            Assert.True((await owner.GetAsync($"/api/workspaces/{slug}/{page}")).IsSuccessStatusCode, page);

        // News can be switched on later, and off again.
        (await owner.PutAsJsonAsync($"/api/workspaces/{slug}", new { name = "Funny Past", newsShift = true })).EnsureSuccessStatusCode();
        Assert.True(await DbAsync(db => db.Sources.AnyAsync(x => x.WorkspaceId == id)));
        Assert.False(await DbAsync(db => db.TopicSettings.Where(x => x.WorkspaceId == id).Select(x => x.SendToTelegram).SingleAsync()));
        (await owner.PutAsJsonAsync($"/api/workspaces/{slug}", new { newsShift = false })).EnsureSuccessStatusCode();
        w = (await owner.GetFromJsonAsync<MeLite>("/api/me"))!.Workspaces.Single(x => x.Slug == slug);
        Assert.Equal(("Funny Past", false, "#F97316"), (w.Name, w.NewsShift, w.AccentColor));
    }

    [Fact]
    public async Task Each_workspace_has_its_own_accounts_and_its_videos_go_only_there()
    {
        var owner = await factory.SignedInClientAsync(DemoSeeder.OwnerEmail);
        const string main = DemoSeeder.NarasimhaSn;
        (await owner.PostAsync($"/api/workspaces/{main}/channels/instagram/connect", null)).EnsureSuccessStatusCode();
        Assert.Contains("youtube=connected", await ConnectYouTubeAsync(owner, main));
        var slug = await AddAsync(owner, "Second Channel");
        var ig = $"/api/workspaces/{slug}/channels/instagram";

        // The accounts of the other workspace are refused, also when nothing is chosen.
        var taken = await ConnectYouTubeAsync(owner, slug);
        Assert.Contains("youtube=error", taken);
        Assert.Contains("already connected", Uri.UnescapeDataString(taken).Replace('+', ' '));
        Assert.Contains("already connected", await DetailAsync(await owner.PostAsync($"{ig}/connect", null)));

        var choices = (await (await owner.PostAsJsonAsync($"{ig}/accounts", new { })).Content.ReadFromJsonAsync<List<Choice>>())!;
        Assert.Equal([(FakeInstagram.UserId, (string?)"Narasimha SN"), (FakeInstagram.SecondId, null)], choices.Select(c => (c.Id, c.TakenBy)));
        (await owner.PostAsJsonAsync($"{ig}/connect", new { accountId = FakeInstagram.SecondId })).EnsureSuccessStatusCode();

        factory.YouTube.Channel = "UCsecondChannel0000000002";
        try { Assert.Contains("youtube=connected", await ConnectYouTubeAsync(owner, slug)); }
        finally { factory.YouTube.Channel = FakeYouTube.ChannelId; }

        // A video of this workspace goes to its own Instagram account.
        var uploads = $"/api/workspaces/{slug}/uploads";
        var made = await (await owner.PostAsJsonAsync(uploads, new { fileName = "history.mp4", bytes = 9 })).Content.ReadFromJsonAsync<JsonElement>();
        var id = made.GetProperty("upload").GetProperty("id").GetString();
        factory.Storage.Files[new Uri(made.GetProperty("uploadUrl").GetString()!).AbsolutePath.TrimStart('/')] = ("fake data"u8.ToArray(), "video/mp4");
        (await owner.PostAsync($"{uploads}/{id}/arrived", null)).EnsureSuccessStatusCode();
        (await owner.PutAsJsonAsync($"{uploads}/{id}", new { title = "T", description = "", tags = Array.Empty<string>(), categoryId = "24", privacy = "public", aiContent = false,
            toYouTube = true, toInstagram = true, caption = "C", shareToFeed = true })).EnsureSuccessStatusCode();
        var before = factory.Instagram.Containers.Count();
        (await owner.PostAsJsonAsync($"{uploads}/{id}/approve", new { })).EnsureSuccessStatusCode();
        await InAsync(s => s.GetRequiredService<ScheduleService>().RunDueAsync(CancellationToken.None));
        Assert.Equal(before, factory.Instagram.Containers.Count());
        Assert.Single(factory.Instagram.Calls, c => c.Method == "POST" && c.Path == $"/v25.0/{FakeInstagram.SecondId}/media");
        Assert.Equal(2, await DbAsync(db => db.Publications.CountAsync(p => p.UploadId == Guid.Parse(id!) && p.Succeeded)));

        // A token of its own: checked, stored encrypted, kept on reconnect, and never sent back.
        Assert.False((await owner.PostAsJsonAsync($"{ig}/connect", new { accountId = "abc", token = FakeInstagram.OwnToken })).IsSuccessStatusCode);
        Assert.False((await owner.PostAsJsonAsync($"{ig}/connect", new { accountId = FakeInstagram.SecondId, token = "wrong" })).IsSuccessStatusCode);
        (await owner.PostAsJsonAsync($"{ig}/connect", new { accountId = FakeInstagram.SecondId, token = FakeInstagram.OwnToken })).EnsureSuccessStatusCode();
        (await owner.PostAsync($"{ig}/connect", null)).EnsureSuccessStatusCode();
        Assert.Equal(FakeInstagram.OwnToken, factory.Instagram.Calls.Last().Authorization);
        var row = await DbAsync(db => db.ChannelConnections.AsNoTracking().SingleAsync(c => c.Channel == InstagramConnector.Channel && c.AccountId == FakeInstagram.SecondId));
        Assert.DoesNotContain(FakeInstagram.OwnToken, row.ProtectedToken);
        Assert.DoesNotContain(FakeInstagram.OwnToken, await owner.GetStringAsync($"/api/workspaces/{slug}/channels"));
        Assert.DoesNotContain(FakeInstagram.OwnToken, await owner.GetStringAsync($"/api/workspaces/{slug}/activity"));
        (await owner.PostAsync($"/api/workspaces/{main}/channels/instagram/connect", null)).EnsureSuccessStatusCode();
        Assert.Equal(FakeInstagram.Token, factory.Instagram.Calls.Last().Authorization);
    }
}
