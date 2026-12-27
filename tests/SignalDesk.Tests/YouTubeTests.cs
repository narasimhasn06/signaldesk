using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SignalDesk.Core.Domain;
using SignalDesk.Infrastructure.Channels;
using SignalDesk.Infrastructure.Media;
using SignalDesk.Infrastructure.Persistence;
using SignalDesk.Infrastructure.Seed;

namespace SignalDesk.Tests;

/// <summary>Day 9: connect YouTube (encrypted refresh token), upload an approved Short once, quota guard, status read-back.</summary>
[Collection(ApiCollection.Name)]
public class YouTubeTests(ApiFactory factory)
{
    private sealed record ChannelLite(string Channel, bool Connected, string? AccountName, DateTime? ExpiresAt, bool CanConnect, string? Reason);
    private sealed record ChannelsLite(List<ChannelLite> Channels, bool CanManage);
    private sealed record YouTubeLite(string State, string Reason, bool Connected, int Remaining, int MaxPerDay, bool CanUpload, string? VideoId,
        string? Url, string? Privacy, string? LastError, bool ByHand, string? UploadedByName, bool ThumbnailSet, string? PlaylistTitle);
    private sealed record VideoLite(string State, string Reason);
    private sealed record PackLite(Guid Id, string Status, VideoLite Video, YouTubeLite YouTube, List<string> Notes);
    private sealed record ActionLite(string Message, PackLite Pack);
    private sealed record TopicLite(Guid Id, string Status);
    private sealed record TopicsLite(List<TopicLite> Topics);
    private sealed record SummaryLite(Guid Id, string Status);
    private sealed record PackListLite(List<SummaryLite> Packs);

    private const string Ws = DemoSeeder.NarasimhaSn;

    private static HttpClient NoRedirect(ApiFactory f, HttpClient signedIn)
    {
        var c = f.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        c.DefaultRequestHeaders.Authorization = signedIn.DefaultRequestHeaders.Authorization;
        return c;
    }

    /// <summary>Connect: the API gives Google's sign-in URL, then Google calls back with a good code.</summary>
    private async Task<string> ConnectAsync(HttpClient owner)
    {
        var start = await owner.PostAsync($"/api/workspaces/{Ws}/channels/youtube/connect", null);
        Assert.True(start.IsSuccessStatusCode, await start.Content.ReadAsStringAsync());
        var url = new Uri((await start.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("url").GetString()!);
        var q = System.Web.HttpUtility.ParseQueryString(url.Query);
        var back = await NoRedirect(factory, owner).GetAsync($"/api/channels/youtube/callback?code={FakeYouTube.Code}&state={Uri.EscapeDataString(q["state"]!)}");
        Assert.Contains("youtube=connected", back.Headers.Location!.ToString());
        return url.ToString();
    }

    [Fact]
    public async Task YouTube_connects_with_an_encrypted_refresh_token_and_disconnect_revokes_it()
    {
        var owner = await factory.SignedInClientAsync(DemoSeeder.OwnerEmail);
        // Fictional and drafts-only workspaces never connect.
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsync($"/api/workspaces/{DemoSeeder.Dhruvika}/channels/youtube/connect", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsync($"/api/workspaces/{DemoSeeder.KoduLabs}/channels/youtube/connect", null)).StatusCode);
        var editor = await factory.SignedInClientAsync(DemoSeeder.EditorEmail);
        Assert.Equal(HttpStatusCode.Forbidden, (await editor.PostAsync($"/api/workspaces/{DemoSeeder.Dhruvika}/channels/youtube/connect", null)).StatusCode);

        // The sign-in URL asks for offline access (a refresh token) and the upload scope.
        var start = await owner.PostAsync($"/api/workspaces/{Ws}/channels/youtube/connect", null);
        var url = new Uri((await start.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("url").GetString()!);
        Assert.Equal("https://accounts.google.test/o/oauth2/v2/auth", url.GetLeftPart(UriPartial.Path));
        var q = System.Web.HttpUtility.ParseQueryString(url.Query);
        Assert.Equal((ApiFactory.GoogleClientId, "offline", "select_account consent"), (q["client_id"], q["access_type"], q["prompt"]));
        Assert.Contains("youtube.upload", q["scope"]);
        var state = q["state"]!;

        var noRedirect = NoRedirect(factory, owner);
        Assert.Contains("youtube=error", (await noRedirect.GetAsync($"/api/channels/youtube/callback?code={FakeYouTube.Code}&state=forged")).Headers.Location!.ToString());
        Assert.Contains("You cancelled", (await noRedirect.GetAsync($"/api/channels/youtube/callback?error=access_denied&state={Uri.EscapeDataString(state)}")).Headers.Location!.ToString());
        Assert.Contains("refresh token", (await noRedirect.GetAsync($"/api/channels/youtube/callback?code={FakeYouTube.NoRefreshCode}&state={Uri.EscapeDataString(state)}")).Headers.Location!.ToString());

        var back = await noRedirect.GetAsync($"/api/channels/youtube/callback?code={FakeYouTube.Code}&state={Uri.EscapeDataString(state)}");
        Assert.StartsWith("http://localhost:5176/settings?youtube=connected", back.Headers.Location!.ToString());
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SignalDeskDbContext>();
            var conn = await db.ChannelConnections.AsNoTracking().SingleAsync(c => c.Channel == "youtube" && db.Workspaces.Any(w => w.Id == c.WorkspaceId && w.Slug == Ws));
            Assert.Equal(FakeYouTube.ChannelId, conn.AccountId);
            Assert.DoesNotContain(FakeYouTube.Refresh, conn.ProtectedToken);
            Assert.Equal(FakeYouTube.Refresh, scope.ServiceProvider.GetRequiredService<TokenProtector>().Unprotect(conn.ProtectedToken));
            Assert.InRange(conn.ExpiresAt - conn.ConnectedAt, TimeSpan.FromDays(7) - TimeSpan.FromMinutes(1), TimeSpan.FromDays(7) + TimeSpan.FromMinutes(1));
        }
        var list = (await owner.GetFromJsonAsync<ChannelsLite>($"/api/workspaces/{Ws}/channels"))!;
        var yt = list.Channels.Single(c => c.Channel == "youtube");
        Assert.True(yt.Connected);
        Assert.Equal("Narasimha Test Channel (@narasimha-test)", yt.AccountName);
        var raw = await owner.GetStringAsync($"/api/workspaces/{Ws}/channels");
        Assert.DoesNotContain(FakeYouTube.Refresh, raw);

        // Disconnect asks Google to revoke the token and forgets it.
        var revokes = factory.YouTube.Revokes.Count();
        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync($"/api/workspaces/{Ws}/channels/youtube")).StatusCode);
        Assert.Equal(revokes + 1, factory.YouTube.Revokes.Count());
        Assert.Contains($"token={FakeYouTube.Refresh}", factory.YouTube.Revokes.Last().Body);
        Assert.False((await owner.GetFromJsonAsync<ChannelsLite>($"/api/workspaces/{Ws}/channels"))!.Channels.Single(c => c.Channel == "youtube").Connected);
    }

    [Fact]
    public async Task An_approved_Short_uploads_once_with_its_metadata_and_the_AI_disclosure()
    {
        var owner = await factory.SignedInClientAsync(DemoSeeder.OwnerEmail);
        await ConnectAsync(owner);
        var pack = await ApprovedShortAsync(owner);

        var ready = (await owner.GetFromJsonAsync<PackLite>(Url(pack)))!;
        Assert.Equal("Ready", ready.YouTube.State);
        Assert.True(ready.YouTube.CanUpload);
        var editor = await factory.SignedInClientAsync(DemoSeeder.EditorEmail);
        Assert.Equal(HttpStatusCode.Forbidden, (await editor.PostAsJsonAsync($"/api/workspaces/{DemoSeeder.Dhruvika}/packs/{pack}/youtube", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync(Url(pack, "/youtube"), new { privacy = "everyone" })).StatusCode);

        // Playlist for Shorts: chosen from the channel's own playlists.
        var lists = await owner.GetFromJsonAsync<JsonElement>($"/api/workspaces/{Ws}/channels/youtube/playlists");
        Assert.Equal(2, lists.GetProperty("playlists").GetArrayLength());
        Assert.True(lists.GetProperty("canManage").GetBoolean());
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PutAsJsonAsync($"/api/workspaces/{Ws}/channels/youtube/playlist", new { playlistId = "PLnotmine" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await editor.PutAsJsonAsync($"/api/workspaces/{DemoSeeder.Dhruvika}/channels/youtube/playlist", new { playlistId = "x" })).StatusCode);
        (await owner.PutAsJsonAsync($"/api/workspaces/{Ws}/channels/youtube/playlist", new { playlistId = FakeYouTube.PlaylistId })).EnsureSuccessStatusCode();

        var startsBefore = factory.YouTube.UploadStarts.Count();
        var thumbsBefore = factory.YouTube.Thumbnails.Count();
        var playlistBefore = factory.YouTube.PlaylistInserts.Count();
        factory.YouTube.ForcePrivate = true;
        var res = await owner.PostAsJsonAsync(Url(pack, "/youtube"), new { privacy = "public" });
        factory.YouTube.ForcePrivate = false;
        Assert.True(res.IsSuccessStatusCode, await res.Content.ReadAsStringAsync());
        var done = (await res.Content.ReadFromJsonAsync<ActionLite>())!.Pack;
        Assert.Equal("Uploaded", done.YouTube.State);
        Assert.Equal((FakeYouTube.VideoId, $"https://youtube.com/shorts/{FakeYouTube.VideoId}"), (done.YouTube.VideoId, done.YouTube.Url));
        Assert.Equal("private", done.YouTube.Privacy);                   // what YouTube answered (unaudited project)
        Assert.Contains("Uploaded as private", done.YouTube.Reason);
        Assert.False(done.YouTube.ByHand);
        // The Short's thumbnail and the playlist, right after the upload.
        Assert.True(done.YouTube.ThumbnailSet);
        Assert.Equal("AI News Shorts", done.YouTube.PlaylistTitle);
        Assert.Equal(thumbsBefore + 1, factory.YouTube.Thumbnails.Count());
        Assert.True(factory.YouTube.Thumbnails.Last().Bytes > 0);
        Assert.Contains($"videoId={FakeYouTube.VideoId}", factory.YouTube.Thumbnails.Last().Query);
        Assert.Equal(playlistBefore + 1, factory.YouTube.PlaylistInserts.Count());
        Assert.Contains(FakeYouTube.PlaylistId, factory.YouTube.PlaylistInserts.Last().Body);
        Assert.Contains(FakeYouTube.VideoId, factory.YouTube.PlaylistInserts.Last().Body);
        // The thumbnail is in the channel's format (a JPEG made from the face clip), sent as image/jpeg.
        Assert.Contains(factory.Video.Runs, r => r.Any(x => x.EndsWith("thumbnail.jpg", StringComparison.Ordinal)));
        // Applying again sends a fresh thumbnail but never adds the video to the playlist twice.
        var again0 = await owner.PostAsync(Url(pack, "/youtube/extras"), null);
        Assert.Contains("Thumbnail set", (await again0.Content.ReadFromJsonAsync<ActionLite>())!.Message);
        Assert.Equal(thumbsBefore + 2, factory.YouTube.Thumbnails.Count());
        Assert.Equal(playlistBefore + 1, factory.YouTube.PlaylistInserts.Count());

        // One resumable upload, with a fresh access token from the stored refresh token.
        var startCall = Assert.Single(factory.YouTube.UploadStarts.Skip(startsBefore));
        Assert.Equal(FakeYouTube.RefreshedAccess, startCall.Authorization);
        using var meta = JsonDocument.Parse(startCall.Body);
        var snippet = meta.RootElement.GetProperty("snippet");
        var status = meta.RootElement.GetProperty("status");
        Assert.Contains("#Shorts", snippet.GetProperty("description").GetString());
        Assert.Equal("28", snippet.GetProperty("categoryId").GetString());
        Assert.Equal("en", snippet.GetProperty("defaultLanguage").GetString());
        Assert.True(snippet.GetProperty("title").GetString()!.Length is > 0 and <= 100);
        Assert.Equal("public", status.GetProperty("privacyStatus").GetString());
        Assert.True(status.GetProperty("containsSyntheticMedia").GetBoolean());
        Assert.False(status.GetProperty("selfDeclaredMadeForKids").GetBoolean());
        var put = factory.YouTube.UploadPuts.Last();
        Assert.True(put.Bytes > 0);
        Assert.Equal(put.Bytes.ToString(), startCall.UploadLength);

        // Never twice.
        var again = await owner.PostAsJsonAsync(Url(pack, "/youtube"), new { privacy = "public" });
        Assert.True(again.IsSuccessStatusCode);
        Assert.Contains("already on YouTube", (await again.Content.ReadFromJsonAsync<ActionLite>())!.Message);
        Assert.Equal(startsBefore + 1, factory.YouTube.UploadStarts.Count());

        // Made public in YouTube Studio: Check status reads it back.
        factory.YouTube.PrivacyNow = "public";
        var checkedRes = await owner.PostAsync(Url(pack, "/youtube/refresh"), null);
        Assert.True(checkedRes.IsSuccessStatusCode, await checkedRes.Content.ReadAsStringAsync());
        Assert.Equal("public", (await checkedRes.Content.ReadFromJsonAsync<ActionLite>())!.Pack.YouTube.Privacy);
        factory.YouTube.PrivacyNow = "private";

        // The locked API copy can't be made public, so the owner uploads by hand and pastes the link.
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync(Url(pack, "/youtube/manual"), new { url = "https://example.com/watch?v=abcdefghijk" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await editor.PostAsJsonAsync($"/api/workspaces/{DemoSeeder.Dhruvika}/packs/{pack}/youtube/manual", new { url = "x" })).StatusCode);
        var byHand = await owner.PostAsJsonAsync(Url(pack, "/youtube/manual"), new { url = "https://youtube.com/shorts/Abc-def_123?feature=share" });
        Assert.True(byHand.IsSuccessStatusCode, await byHand.Content.ReadAsStringAsync());
        var manual = (await byHand.Content.ReadFromJsonAsync<ActionLite>())!.Pack.YouTube;
        Assert.Equal(("Uploaded", "Abc-def_123", "public", true), (manual.State, manual.VideoId, manual.Privacy, manual.ByHand));
        Assert.Equal("https://youtube.com/shorts/Abc-def_123", manual.Url);
        Assert.Equal(startsBefore + 1, factory.YouTube.UploadStarts.Count());   // no API upload, no quota
        Assert.False(manual.ThumbnailSet);
        // The hand upload gets the thumbnail and playlist too.
        var fixedUp = (await (await owner.PostAsync(Url(pack, "/youtube/extras"), null)).Content.ReadFromJsonAsync<ActionLite>())!.Pack.YouTube;
        Assert.True(fixedUp.ThumbnailSet);
        Assert.Equal("AI News Shorts", fixedUp.PlaylistTitle);
        Assert.Contains("videoId=Abc-def_123", factory.YouTube.Thumbnails.Last().Query);
        (await owner.PutAsJsonAsync($"/api/workspaces/{Ws}/channels/youtube/playlist", new { playlistId = (string?)null })).EnsureSuccessStatusCode();

        // Deleted in YouTube Studio: Check status frees the pack (the fake knows only the API video, so the hand upload reads as deleted).
        var gone = await owner.PostAsync(Url(pack, "/youtube/refresh"), null);
        Assert.True(gone.IsSuccessStatusCode, await gone.Content.ReadAsStringAsync());
        var goneBody = (await gone.Content.ReadFromJsonAsync<ActionLite>())!;
        Assert.Contains("no longer on YouTube", goneBody.Message);
        Assert.Equal(FakeYouTube.VideoId, goneBody.Pack.YouTube.VideoId);      // back to the API upload, which still exists

        // Quota guard: three uploads in 24 hours use up the workspace's day.
        Guid[] extra;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SignalDeskDbContext>();
            var row = await db.Publications.AsNoTracking().SingleAsync(p => p.PackId == pack && p.Channel == ContentChannel.YouTube && p.Succeeded && p.CompositionId != null);
            var used = await db.Publications.CountAsync(p => p.WorkspaceId == row.WorkspaceId && p.Channel == ContentChannel.YouTube && p.Succeeded
                && p.CompositionId != null && p.CreatedAt > DateTime.UtcNow.AddHours(-24));
            var fillers = Enumerable.Range(0, Math.Max(0, 3 - used)).Select(_ => new Publication
            {
                WorkspaceId = row.WorkspaceId, PackId = pack, DraftId = row.DraftId, Channel = ContentChannel.YouTube, Succeeded = true, CompositionId = row.CompositionId,
                ExternalId = "filler", CreatedAt = DateTime.UtcNow, CreatedBy = "test",
            }).ToList();
            db.Publications.AddRange(fillers);
            await db.SaveChangesAsync();
            extra = fillers.Select(f => f.Id).ToArray();
        }
        Assert.Equal(0, (await owner.GetFromJsonAsync<PackLite>(Url(pack)))!.YouTube.Remaining);
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SignalDeskDbContext>();
            await db.Publications.Where(p => extra.Contains(p.Id)).ExecuteDeleteAsync();
        }

        // The API copy deleted in YouTube Studio too: the pack is ready to upload again (not shown as a failure).
        factory.YouTube.Deleted[FakeYouTube.VideoId] = true;
        try
        {
            var freed = (await (await owner.PostAsync(Url(pack, "/youtube/refresh"), null)).Content.ReadFromJsonAsync<ActionLite>())!.Pack.YouTube;
            Assert.Equal("Ready", freed.State);
            Assert.Contains("deleted on YouTube", freed.Reason);
            Assert.True(freed.CanUpload);
        }
        finally { factory.YouTube.Deleted.Clear(); }
    }

    [Fact]
    public async Task A_refused_refresh_token_asks_the_owner_to_reconnect()
    {
        using var scope = factory.Services.CreateScope();
        var client = scope.ServiceProvider.GetRequiredService<YouTubeClient>();
        Assert.Equal(FakeYouTube.RefreshedAccess, await client.RefreshAsync(FakeYouTube.Refresh, CancellationToken.None));
        var ex = await Assert.ThrowsAsync<YouTubeAuthException>(() => client.RefreshAsync(FakeYouTube.Revoked, CancellationToken.None));
        Assert.Contains("reconnect YouTube in Settings", ex.Message);
    }

    [Fact]
    public async Task Fictional_and_unapproved_Shorts_are_not_uploaded()
    {
        var owner = await factory.SignedInClientAsync(DemoSeeder.OwnerEmail);
        var fictional = await PackAsync(owner, DemoSeeder.Dhruvika);
        var p = (await owner.GetFromJsonAsync<PackLite>($"/api/workspaces/{DemoSeeder.Dhruvika}/packs/{fictional}"))!;
        Assert.Equal("NotAllowed", p.YouTube.State);
        Assert.False(p.YouTube.CanUpload);
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync($"/api/workspaces/{DemoSeeder.Dhruvika}/packs/{fictional}/youtube", new { })).StatusCode);

        // A real workspace, but no approved Short: nothing goes out.
        await ConnectAsync(owner);
        var pack = await PackAsync(owner, Ws);
        var before = factory.YouTube.UploadStarts.Count();
        var state = (await owner.GetFromJsonAsync<PackLite>(Url(pack)))!.YouTube;
        if (state.State != "Uploaded")
        {
            Assert.Equal("NotReady", state.State);
            Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync(Url(pack, "/youtube"), new { })).StatusCode);
        }
        Assert.Equal(before, factory.YouTube.UploadStarts.Count());
    }

    /// <summary>A unique word without digits (digits would be checked as claims).</summary>
    private static string Letters() => new(Guid.NewGuid().ToString("N").Select(c => (char)('a' + c % 16)).ToArray());

    private static string Url(Guid pack, string rest = "") => $"/api/workspaces/{Ws}/packs/{pack}{rest}";

    private static async Task<Guid> PackAsync(HttpClient owner, string ws)
    {
        (await owner.PostAsync($"/api/workspaces/{ws}/shifts", null)).EnsureSuccessStatusCode();
        var topics = (await owner.GetFromJsonAsync<TopicsLite>($"/api/workspaces/{ws}/topics"))!;
        var card = topics.Topics.FirstOrDefault(t => t.Status == "Card");
        if (card is null)
            return (await owner.GetFromJsonAsync<PackListLite>($"/api/workspaces/{ws}/packs"))!.Packs.First(p => p.Status != "Published").Id;
        (await owner.PostAsync($"/api/workspaces/{ws}/topics/{card.Id}/pick", null)).EnsureSuccessStatusCode();
        var res = await owner.PostAsync($"/api/workspaces/{ws}/topics/{card.Id}/pack", null);
        res.EnsureSuccessStatusCode();
        return (await res.Content.ReadFromJsonAsync<ActionLite>())!.Pack.Id;
    }

    /// <summary>A Narasimha SN pack with a fresh script, rendered and composed (fakes), and its Short approved.</summary>
    private async Task<Guid> ApprovedShortAsync(HttpClient owner)
    {
        var pack = await PackAsync(owner, Ws);
        var edit = await owner.PutAsJsonAsync(Url(pack, "/drafts/script"),
            new { body = $"A short hook, take {Letters()}.\n\nOne beat about the news, in plain words.\n\nFollow for more." });
        Assert.True(edit.IsSuccessStatusCode, await edit.Content.ReadAsStringAsync());
        (await owner.PostAsync(Url(pack, "/render"), null)).EnsureSuccessStatusCode();
        using (var scope = factory.Services.CreateScope())
        {
            var renders = scope.ServiceProvider.GetRequiredService<RenderService>();
            while (await renders.ProcessNextAsync(CancellationToken.None) is not null) { }
            var composer = scope.ServiceProvider.GetRequiredService<ComposeService>();
            while (await composer.ProcessNextAsync(CancellationToken.None) is not null) { }
        }
        var approve = await owner.PostAsync(Url(pack, "/approve?channel=video"), null);
        Assert.True(approve.IsSuccessStatusCode, await approve.Content.ReadAsStringAsync());
        return pack;
    }
}
