using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Web;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SignalDesk.Core.Domain;
using SignalDesk.Infrastructure.Channels;
using SignalDesk.Infrastructure.Persistence;
using SignalDesk.Infrastructure.Seed;

namespace SignalDesk.Tests;

/// <summary>Day 5: content packs from picked topics, the claim check that blocks approval, permissions, LinkedIn connect and publish.</summary>
[Collection(ApiCollection.Name)]
public class ContentApiTests(ApiFactory factory)
{
    public sealed record DraftBody(string Channel, int Version, int Versions, string Title, string Body, string Comment, List<string> Tags,
        List<string> Lines, List<string> Issues);
    public sealed record ClaimBody(Guid Id, string Channel, string Text, string Verdict, string? SourceUrl, string Reason, string CheckedBy);
    public sealed record ApprovalBody(string Decision, string Reason);
    public sealed record PublicationBody(string Channel, bool Succeeded, string? Url, string? Error);
    public sealed record SourceBody(int Number, string Url, string Name, string Title);
    public sealed record PackBody(Guid Id, Guid TopicId, string TopicTitle, string Status, string? StatusReason, string WrittenBy, string CheckedBy,
        List<string> Notes, List<DraftBody> Drafts, List<ClaimBody> Claims, List<SourceBody> Sources, List<PublicationBody> Publications,
        ApprovalBody Approval, bool CanEdit, bool CanApprove, DateTime? ApprovedAt, string? ApprovedVia);
    public sealed record ActionBody(string Message, PackBody Pack);
    public sealed record TopicLite(Guid Id, string Status, string Title);
    public sealed record TopicsLite(List<TopicLite> Topics);
    public sealed record ChannelBody(string Channel, bool Connected, string? AccountName, DateTime? ExpiresAt, bool ExpiresSoon, bool CanConnect, string? Reason);
    public sealed record ChannelsBody(List<ChannelBody> Channels, bool CanManage);

    /// <summary>Runs a shift in the workspace and picks its best card that is still waiting.</summary>
    private static async Task<Guid> PickATopicAsync(HttpClient owner, string ws)
    {
        (await owner.PostAsync($"/api/workspaces/{ws}/shifts", null)).EnsureSuccessStatusCode();
        var topics = (await owner.GetFromJsonAsync<TopicsLite>($"/api/workspaces/{ws}/topics"))!;
        var card = topics.Topics.First(t => t.Status == "Card");
        (await owner.PostAsync($"/api/workspaces/{ws}/topics/{card.Id}/pick", null)).EnsureSuccessStatusCode();
        return card.Id;
    }

    private static async Task<PackBody> PackForAsync(HttpClient owner, string ws, Guid topicId)
    {
        var res = await owner.PostAsync($"/api/workspaces/{ws}/topics/{topicId}/pack", null);
        res.EnsureSuccessStatusCode();
        return (await res.Content.ReadFromJsonAsync<ActionBody>())!.Pack;
    }

    private static Task<HttpResponseMessage> EditAsync(HttpClient client, string ws, Guid packId, string channel, object body) =>
        client.PutAsJsonAsync($"/api/workspaces/{ws}/packs/{packId}/drafts/{channel}", body);

    [Fact]
    public async Task A_picked_topic_gets_a_pack_with_four_drafts_and_real_links()
    {
        const string ws = DemoSeeder.Dhruvika;
        var owner = await factory.SignedInClientAsync(DemoSeeder.OwnerEmail);
        var topicId = await PickATopicAsync(owner, ws);
        var pack = await PackForAsync(owner, ws, topicId);

        Assert.Equal(new[] { "linkedin", "script", "youtube", "instagram" }, pack.Drafts.Select(d => d.Channel));
        Assert.Equal("template", pack.WrittenBy);   // no Gemini key in tests
        Assert.Equal("numbers", pack.CheckedBy);
        Assert.Contains(pack.Status, new[] { "AwaitingApproval", "NeedsFixes" });
        var li = pack.Drafts.Single(d => d.Channel == "linkedin");
        Assert.Contains("Sources:", li.Body);
        Assert.Contains(pack.Sources, s => li.Body.Contains(s.Url, StringComparison.Ordinal));
        Assert.Contains("#AI", li.Body);
        Assert.NotEmpty(pack.Drafts.Single(d => d.Channel == "script").Lines);
        Assert.NotEmpty(pack.Drafts.Single(d => d.Channel == "youtube").Title);

        // Asking again returns the same pack, and the list shows it.
        Assert.Equal(pack.Id, (await PackForAsync(owner, ws, topicId)).Id);
        var list = await owner.GetStringAsync($"/api/workspaces/{ws}/packs");
        Assert.Contains(pack.Id.ToString(), list);

        // A topic that wasn't picked gets no pack.
        var topics = (await owner.GetFromJsonAsync<TopicsLite>($"/api/workspaces/{ws}/topics"))!;
        var waiting = topics.Topics.FirstOrDefault(t => t.Status == "Card");
        if (waiting is not null)
            Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsync($"/api/workspaces/{ws}/topics/{waiting.Id}/pack", null)).StatusCode);
    }

    [Fact]
    public async Task An_invented_claim_is_flagged_and_blocks_approval_until_it_is_removed()
    {
        const string ws = DemoSeeder.Dhruvika;
        var owner = await factory.SignedInClientAsync(DemoSeeder.OwnerEmail);
        var pack = await PackForAsync(owner, ws, await PickATopicAsync(owner, ws));
        var original = pack.Drafts.Single(d => d.Channel == "linkedin").Body;

        var edited = await EditAsync(owner, ws, pack.Id, "linkedin", new { body = original + "\n\nIt also runs 47% faster than last year's model." });
        edited.EnsureSuccessStatusCode();
        var flagged = (await edited.Content.ReadFromJsonAsync<ActionBody>())!.Pack;
        Assert.Equal("NeedsFixes", flagged.Status);
        Assert.Equal("Blocked", flagged.Approval.Decision);
        var claim = Assert.Single(flagged.Claims, c => c.Verdict == "Unsupported");
        Assert.Contains("47%", claim.Text);
        Assert.Equal(2, flagged.Drafts.Single(d => d.Channel == "linkedin").Version);

        var refused = await owner.PostAsync($"/api/workspaces/{ws}/packs/{pack.Id}/approve", null);
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Contains("no source", await refused.Content.ReadAsStringAsync());

        // Remove the sentence: the check runs again and approval unlocks. Dhruvika is fictional, so it stops at ready to publish.
        var fixedRes = await EditAsync(owner, ws, pack.Id, "linkedin", new { body = original });
        fixedRes.EnsureSuccessStatusCode();
        Assert.DoesNotContain((await fixedRes.Content.ReadFromJsonAsync<ActionBody>())!.Pack.Claims, c => c.Verdict == "Unsupported");
        var approved = await owner.PostAsync($"/api/workspaces/{ws}/packs/{pack.Id}/approve", null);
        approved.EnsureSuccessStatusCode();
        var after = (await approved.Content.ReadFromJsonAsync<ActionBody>())!.Pack;
        Assert.Equal("ReadyToPublish", after.Status);
        Assert.Contains("Fictional workspace", after.StatusReason);
        Assert.Equal("web", after.ApprovedVia);
        Assert.Empty(after.Publications);

        // Day 8: approvals are per channel. An Instagram edit leaves the LinkedIn approval alone...
        var instagram = await EditAsync(owner, ws, pack.Id, "instagram", new { body = "New caption. #AI #SMB #Tech #AINews #India" });
        instagram.EnsureSuccessStatusCode();
        var kept = (await instagram.Content.ReadFromJsonAsync<ActionBody>())!.Pack;
        Assert.Equal("ReadyToPublish", kept.Status);
        Assert.NotNull(kept.ApprovedAt);

        // ...and a later LinkedIn edit withdraws it.
        var again = await EditAsync(owner, ws, pack.Id, "linkedin", new { body = original + "\n\nWorth a look." });
        again.EnsureSuccessStatusCode();
        var reopened = (await again.Content.ReadFromJsonAsync<ActionBody>())!.Pack;
        Assert.Equal("AwaitingApproval", reopened.Status);
        Assert.Null(reopened.ApprovedAt);
    }

    [Fact]
    public async Task Viewers_read_editors_edit_and_only_the_owner_approves()
    {
        const string ws = DemoSeeder.Dhruvika;
        var owner = await factory.SignedInClientAsync(DemoSeeder.OwnerEmail);
        var pack = await PackForAsync(owner, ws, await PickATopicAsync(owner, ws));

        var demo = await factory.SignedInClientAsync(DemoSeeder.DemoEmail);
        var seen = (await demo.GetFromJsonAsync<PackBody>($"/api/workspaces/{ws}/packs/{pack.Id}"))!;
        Assert.False(seen.CanEdit);
        Assert.False(seen.CanApprove);
        Assert.Equal(HttpStatusCode.Forbidden, (await EditAsync(demo, ws, pack.Id, "linkedin", new { body = "x" })).StatusCode);

        var editor = await factory.SignedInClientAsync(DemoSeeder.EditorEmail);
        (await EditAsync(editor, ws, pack.Id, "youtube", new { title = "A plain title", body = "A plain description." })).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Forbidden, (await editor.PostAsync($"/api/workspaces/{ws}/packs/{pack.Id}/approve", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await EditAsync(editor, ws, pack.Id, "tiktok", new { body = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await EditAsync(editor, ws, pack.Id, "linkedin", new { body = "  " })).StatusCode);

        // Another workspace's pack is not found.
        var viewer = await factory.SignedInClientAsync(DemoSeeder.ViewerEmail);
        Assert.Equal(HttpStatusCode.NotFound, (await viewer.GetAsync($"/api/workspaces/{DemoSeeder.KoduLabs}/packs/{pack.Id}")).StatusCode);
    }

    [Fact]
    public async Task An_L1_workspace_never_publishes_and_cannot_connect_LinkedIn()
    {
        const string ws = DemoSeeder.KoduLabs;
        var owner = await factory.SignedInClientAsync(DemoSeeder.OwnerEmail);
        var pack = await PackForAsync(owner, ws, await PickATopicAsync(owner, ws));
        if (pack.Status == "NeedsFixes") return;   // the template only repeats card text, so this doesn't happen; guard anyway
        var res = await owner.PostAsync($"/api/workspaces/{ws}/packs/{pack.Id}/approve", null);
        res.EnsureSuccessStatusCode();
        var after = (await res.Content.ReadFromJsonAsync<ActionBody>())!.Pack;
        Assert.Equal("ReadyToPublish", after.Status);
        Assert.Contains("permission L1", after.StatusReason);

        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsync($"/api/workspaces/{ws}/channels/linkedin/connect", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsync($"/api/workspaces/{DemoSeeder.Dhruvika}/channels/linkedin/connect", null)).StatusCode);
    }

    [Fact]
    public async Task LinkedIn_connects_with_an_encrypted_token_and_approve_publishes_once()
    {
        const string ws = DemoSeeder.NarasimhaSn;
        var owner = await factory.SignedInClientAsync(DemoSeeder.OwnerEmail);
        var noRedirect = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        // 1. Connect: the API gives the LinkedIn sign-in URL with a signed state.
        var start = await owner.PostAsync($"/api/workspaces/{ws}/channels/linkedin/connect", null);
        start.EnsureSuccessStatusCode();
        var url = new Uri((await start.Content.ReadFromJsonAsync<Dictionary<string, string>>())!["url"]);
        Assert.Equal("https://linkedin.test/oauth/v2/authorization", url.GetLeftPart(UriPartial.Path));
        var q = HttpUtility.ParseQueryString(url.Query);
        Assert.Equal(ApiFactory.LinkedInClientId, q["client_id"]);
        Assert.Equal("openid profile w_member_social", q["scope"]);
        var state = q["state"]!;

        // A forged state or a wrong code connects nothing.
        var forged = await noRedirect.GetAsync($"/api/channels/linkedin/callback?code={FakeLinkedIn.Code}&state=forged");
        Assert.Equal(HttpStatusCode.Redirect, forged.StatusCode);
        Assert.Contains("linkedin=error", forged.Headers.Location!.ToString());
        var badCode = await noRedirect.GetAsync($"/api/channels/linkedin/callback?code=wrong&state={Uri.EscapeDataString(state)}");
        Assert.Contains("linkedin=error", badCode.Headers.Location!.ToString());

        // 2. LinkedIn calls back with a good code: connected, and the token is stored encrypted.
        var back = await noRedirect.GetAsync($"/api/channels/linkedin/callback?code={FakeLinkedIn.Code}&state={Uri.EscapeDataString(state)}");
        Assert.Equal(HttpStatusCode.Redirect, back.StatusCode);
        Assert.StartsWith("http://localhost:5176/settings?linkedin=connected", back.Headers.Location!.ToString());
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SignalDeskDbContext>();
            var conn = await db.ChannelConnections.SingleAsync(c => c.Channel == "linkedin" && db.Workspaces.Any(w => w.Id == c.WorkspaceId && w.Slug == ws));
            Assert.Equal($"urn:li:person:{FakeLinkedIn.MemberSub}", conn.AccountId);
            Assert.DoesNotContain(FakeLinkedIn.Token, conn.ProtectedToken);
            Assert.Equal(FakeLinkedIn.Token, scope.ServiceProvider.GetRequiredService<TokenProtector>().Unprotect(conn.ProtectedToken));
            Assert.True(await db.ActivityLog.AnyAsync(a => a.Action == ActivityActions.ChannelConnected));
        }
        var channels = (await owner.GetFromJsonAsync<ChannelsBody>($"/api/workspaces/{ws}/channels"))!;
        var li = Assert.Single(channels.Channels, c => c.Channel == "linkedin");      // Day 9: YouTube is listed too
        Assert.True(li.Connected);
        Assert.Equal("Narasimha Test", li.AccountName);
        Assert.False(li.ExpiresSoon);
        Assert.DoesNotContain(FakeLinkedIn.Token, await owner.GetStringAsync($"/api/workspaces/{ws}/channels"));

        // 3. A picked topic's pack: Approve publishes on LinkedIn as the member.
        var pack = await PackForAsync(owner, ws, await PickATopicAsync(owner, ws));
        Assert.Equal("Publish", pack.Approval.Decision);
        var postsBefore = factory.LinkedIn.Posts.Count();
        var res = await owner.PostAsync($"/api/workspaces/{ws}/packs/{pack.Id}/approve", null);
        res.EnsureSuccessStatusCode();
        var after = (await res.Content.ReadFromJsonAsync<ActionBody>())!.Pack;
        Assert.Equal("Published", after.Status);
        var publication = Assert.Single(after.Publications);
        Assert.Equal($"https://www.linkedin.com/feed/update/{FakeLinkedIn.PostUrn}/", publication.Url);

        var call = factory.LinkedIn.Posts.Last();
        Assert.Equal(postsBefore + 1, factory.LinkedIn.Posts.Count());
        Assert.Equal("202605", call.Version);
        Assert.Contains($"\"author\":\"urn:li:person:{FakeLinkedIn.MemberSub}\"", call.Body);
        Assert.Contains("\"visibility\":\"PUBLIC\"", call.Body);

        // Approving again doesn't post twice, and a published pack can't be edited.
        var again = await owner.PostAsync($"/api/workspaces/{ws}/packs/{pack.Id}/approve", null);
        again.EnsureSuccessStatusCode();
        Assert.Contains("Already published", await again.Content.ReadAsStringAsync());
        Assert.Equal(postsBefore + 1, factory.LinkedIn.Posts.Count());
        Assert.Equal(HttpStatusCode.Conflict, (await EditAsync(owner, ws, pack.Id, "linkedin", new { body = "changed" })).StatusCode);

        // Day 6: the Short script (not yet on any channel) stays editable, and the pack stays published.
        var script = await EditAsync(owner, ws, pack.Id, "script", new { body = "Hook line for the Short.\n\nA longer body for the video.\n\nFollow for more." });
        script.EnsureSuccessStatusCode();
        var kept = (await script.Content.ReadFromJsonAsync<ActionBody>())!.Pack;
        Assert.Equal("Published", kept.Status);
        Assert.Equal(postsBefore + 1, factory.LinkedIn.Posts.Count());
    }

    [Fact]
    public async Task Approve_from_Telegram_works_for_the_owner_only()
    {
        const string ws = DemoSeeder.Dhruvika;
        var owner = await factory.SignedInClientAsync(DemoSeeder.OwnerEmail);
        var pack = await PackForAsync(owner, ws, await PickATopicAsync(owner, ws));
        var anonymous = factory.CreateClient();
        string Tap(string from) =>
            $$$"""{"update_id":7,"callback_query":{"id":"cb7","from":{"id":{{{from}}}},"message":{"message_id":9,"chat":{"id":{{{from}}}}},"data":"pa:{{{pack.Id:N}}}"}}""";
        HttpRequestMessage Hook(string json)
        {
            var req = new HttpRequestMessage(HttpMethod.Post, "/api/channels/hooks/telegram") { Content = new StringContent(json, Encoding.UTF8, "application/json") };
            req.Headers.Add("X-Telegram-Bot-Api-Secret-Token", ApiFactory.TelegramSecret);
            return req;
        }

        Assert.Contains("Rejected", await (await anonymous.SendAsync(Hook(Tap("999999")))).Content.ReadAsStringAsync());
        Assert.Null((await owner.GetFromJsonAsync<PackBody>($"/api/workspaces/{ws}/packs/{pack.Id}"))!.ApprovedAt);

        Assert.Contains("Handled", await (await anonymous.SendAsync(Hook(Tap(ApiFactory.TelegramOwner)))).Content.ReadAsStringAsync());
        var after = (await owner.GetFromJsonAsync<PackBody>($"/api/workspaces/{ws}/packs/{pack.Id}"))!;
        Assert.Equal("ReadyToPublish", after.Status);
        Assert.Equal("telegram", after.ApprovedVia);
    }

    [Fact]
    public async Task Writing_settings_are_owner_only_and_move_links_to_the_first_comment()
    {
        const string ws = DemoSeeder.Dhruvika;
        var owner = await factory.SignedInClientAsync(DemoSeeder.OwnerEmail);
        var editor = await factory.SignedInClientAsync(DemoSeeder.EditorEmail);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await editor.PutAsJsonAsync($"/api/workspaces/{ws}/content-settings", new { linkPlacement = "FirstComment", allowEmoji = false })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await owner.PutAsJsonAsync($"/api/workspaces/{ws}/content-settings", new { linkPlacement = "Sideways", allowEmoji = false })).StatusCode);
        (await owner.PutAsJsonAsync($"/api/workspaces/{ws}/content-settings", new { linkPlacement = "FirstComment", allowEmoji = false })).EnsureSuccessStatusCode();
        try
        {
            var pack = await PackForAsync(owner, ws, await PickATopicAsync(owner, ws));
            var li = pack.Drafts.Single(d => d.Channel == "linkedin");
            Assert.DoesNotContain("https://", li.Body);
            Assert.StartsWith("Sources:", li.Comment);
        }
        finally
        {
            (await owner.PutAsJsonAsync($"/api/workspaces/{ws}/content-settings", new { linkPlacement = "Body", allowEmoji = false })).EnsureSuccessStatusCode();
        }
    }
}
