using System.Net;
using System.Net.Http.Json;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using SignalDesk.Infrastructure.Media;
using SignalDesk.Infrastructure.Seed;

namespace SignalDesk.Tests;

/// <summary>Day 8: version history and restore, rewrite with an instruction, per-channel approval, render estimate, roles, Telegram rewrite.</summary>
[Collection(ApiCollection.Name)]
public class StudioTests(ApiFactory factory)
{
    public sealed record DraftLite(string Channel, int Version, string Body, string Origin);
    public sealed record ClaimLite(string Channel, string Verdict);
    public sealed record VideoLite(string State, string Decision, string Reason, DateTime? ApprovedAt, Guid? CompositionId);
    public sealed record PackLite(Guid Id, string Status, List<DraftLite> Drafts, List<ClaimLite> Claims, DateTime? ApprovedAt, VideoLite Video,
        bool CanApprove, bool CanRequestApproval);
    public sealed record ActionLite(string Message, PackLite Pack);
    public sealed record VersionLite(int Version, bool IsCurrent, string Body, string Origin, string CreatedByName);
    public sealed record EstimateLite(int Characters, double FaceSeconds, long Credits, decimal Usd, string Engine, int ScriptVersion);
    private sealed record TopicLite(Guid Id, string Status);
    private sealed record TopicsLite(List<TopicLite> Topics);
    private sealed record SummaryLite(Guid Id, string Status);
    private sealed record PackListLite(List<SummaryLite> Packs);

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

    private static string Url(string ws, Guid pack, string rest = "") => $"/api/workspaces/{ws}/packs/{pack}{rest}";

    private static async Task<PackLite> OkAsync(HttpResponseMessage res)
    {
        Assert.True(res.IsSuccessStatusCode, await res.Content.ReadAsStringAsync());
        return (await res.Content.ReadFromJsonAsync<ActionLite>())!.Pack;
    }

    [Fact]
    public async Task Edits_rewrites_and_restores_are_versions_of_one_draft()
    {
        const string ws = DemoSeeder.Dhruvika;
        var owner = await factory.SignedInClientAsync(DemoSeeder.OwnerEmail);
        var pack = await PackAsync(owner, ws);
        var versions0 = (await owner.GetFromJsonAsync<List<VersionLite>>(Url(ws, pack, "/drafts/linkedin/versions")))!;
        var first = versions0[^1];
        var start = versions0.Count;

        await OkAsync(await owner.PutAsJsonAsync(Url(ws, pack, "/drafts/linkedin"), new { body = first.Body + "\n\nOne more line." }));
        var rewritten = await owner.PostAsJsonAsync(Url(ws, pack, "/drafts/linkedin/rewrite"), new { instruction = "shorter hook" });
        var afterRewrite = await OkAsync(rewritten);
        Assert.Equal("rewrite", afterRewrite.Drafts.Single(d => d.Channel == "linkedin").Origin);

        var versions = (await owner.GetFromJsonAsync<List<VersionLite>>(Url(ws, pack, "/drafts/linkedin/versions")))!;
        Assert.Equal(start + 2, versions.Count);
        Assert.True(versions[0].IsCurrent);
        Assert.Equal(new[] { "rewrite", "edit" }, versions.Take(2).Select(v => v.Origin));
        Assert.Equal("Narasimha Murthy SN", versions[1].CreatedByName);

        var restored = await OkAsync(await owner.PostAsync(Url(ws, pack, $"/drafts/linkedin/versions/{first.Version}/restore"), null));
        var li = restored.Drafts.Single(d => d.Channel == "linkedin");
        Assert.Equal((start + 3, "restore", first.Body), (li.Version, li.Origin, li.Body));
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsync(Url(ws, pack, $"/drafts/linkedin/versions/{li.Version}/restore"), null)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync(Url(ws, pack, "/drafts/linkedin/rewrite"), new { instruction = new string('x', 2001) })).StatusCode);

        // Viewers read the history but change nothing.
        var demo = await factory.SignedInClientAsync(DemoSeeder.DemoEmail);
        Assert.Equal(HttpStatusCode.OK, (await demo.GetAsync(Url(ws, pack, "/drafts/linkedin/versions"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await demo.PostAsync(Url(ws, pack, $"/drafts/linkedin/versions/{first.Version}/restore"), null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await demo.PostAsJsonAsync(Url(ws, pack, "/drafts/linkedin/rewrite"), new { instruction = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await demo.PostAsync(Url(ws, pack, "/approve?channel=video"), null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await demo.PostAsync(Url(ws, pack, "/request-approval"), null)).StatusCode);
    }

    [Fact]
    public async Task LinkedIn_and_the_Short_are_approved_separately()
    {
        const string ws = DemoSeeder.Dhruvika;
        var owner = await factory.SignedInClientAsync(DemoSeeder.OwnerEmail);
        var pack = await PackAsync(owner, ws);
        await OkAsync(await owner.PutAsJsonAsync(Url(ws, pack, "/drafts/script"),
            new { body = "A short hook.\n\nOne beat about the news, in plain words.\n\nFollow for more." }));

        // Approve LinkedIn only: the Short stays pending (here: no finished Short yet).
        var linkedIn = await OkAsync(await owner.PostAsync(Url(ws, pack, "/approve"), null));
        Assert.Equal("ReadyToPublish", linkedIn.Status);
        Assert.Equal("Blocked", linkedIn.Video.State);                // no finished Short of this script yet
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsync(Url(ws, pack, "/approve?channel=video"), null)).StatusCode);

        // Render and compose (fakes), then approve the Short.
        (await owner.PostAsync(Url(ws, pack, "/render"), null)).EnsureSuccessStatusCode();
        using (var scope = factory.Services.CreateScope())
        {
            var renders = scope.ServiceProvider.GetRequiredService<RenderService>();
            while (await renders.ProcessNextAsync(CancellationToken.None) is not null) { }
            var composer = scope.ServiceProvider.GetRequiredService<ComposeService>();
            while (await composer.ProcessNextAsync(CancellationToken.None) is not null) { }
        }
        var pending = (await owner.GetFromJsonAsync<PackLite>(Url(ws, pack)))!;
        Assert.Equal("Pending", pending.Video.State);
        var editor = await factory.SignedInClientAsync(DemoSeeder.EditorEmail);
        Assert.Equal(HttpStatusCode.Forbidden, (await editor.PostAsync(Url(ws, pack, "/approve?channel=video"), null)).StatusCode);
        var video = await OkAsync(await owner.PostAsync(Url(ws, pack, "/approve?channel=video"), null));
        Assert.Equal("Approved", video.Video.State);
        Assert.NotNull(video.Video.CompositionId);
        Assert.NotNull(video.ApprovedAt);                              // LinkedIn approval untouched

        // A script change withdraws only the Short's approval, and asks for a new render.
        var changed = await OkAsync(await owner.PutAsJsonAsync(Url(ws, pack, "/drafts/script"),
            new { body = "A different hook.\n\nOne beat about the news, in plain words.\n\nFollow for more." }));
        Assert.Equal("Blocked", changed.Video.State);
        Assert.Contains("render the video again", changed.Video.Reason);
        Assert.NotNull(changed.ApprovedAt);
        Assert.Equal("ReadyToPublish", changed.Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsync(Url(ws, pack, "/approve?channel=tiktok"), null)).StatusCode);
    }

    [Fact]
    public async Task The_estimate_prices_a_new_render_before_it_is_started()
    {
        var owner = await factory.SignedInClientAsync(DemoSeeder.OwnerEmail);
        var pack = await PackAsync(owner, DemoSeeder.NarasimhaSn);
        await OkAsync(await owner.PutAsJsonAsync(Url(DemoSeeder.NarasimhaSn, pack, "/drafts/script"),
            new { body = "Five words in the hook.\n\nA body beat that is not on camera at all.\n\nFollow for more news." }));
        var e = (await owner.GetFromJsonAsync<EstimateLite>(Url(DemoSeeder.NarasimhaSn, pack, "/render/estimate")))!;
        Assert.Equal("Lipsync", e.Engine);
        Assert.Equal(89, e.Characters);
        Assert.Equal(4.3, e.FaceSeconds, 1);                           // (5 + 4 words) / 2.6 + 0.8
        Assert.Equal(89 + 581, e.Credits);                             // 4.3 s × 135, rounded up
        Assert.True(e.Usd > 0);
    }

    [Fact]
    public async Task Editors_ask_for_approval_and_Telegram_replies_rewrite_the_post()
    {
        const string ws = DemoSeeder.Dhruvika;
        var owner = await factory.SignedInClientAsync(DemoSeeder.OwnerEmail);
        var pack = await PackAsync(owner, ws);
        var editor = await factory.SignedInClientAsync(DemoSeeder.EditorEmail);
        var p = (await editor.GetFromJsonAsync<PackLite>(Url(ws, pack)))!;
        Assert.True(p.CanRequestApproval);
        Assert.False(p.CanApprove);
        var asked = await editor.PostAsync(Url(ws, pack, "/request-approval"), null);
        Assert.Equal(HttpStatusCode.Conflict, asked.StatusCode);       // no Telegram bot in tests
        Assert.Contains("Telegram is not set up", await asked.Content.ReadAsStringAsync());

        // The owner replies to Echo's "what should change?" question.
        var before = p.Drafts.Single(d => d.Channel == "linkedin").Version;
        var json = $$$"""
            {"update_id":81,"message":{"message_id":12,"from":{"id":{{{ApiFactory.TelegramOwner}}}},"chat":{"id":{{{ApiFactory.TelegramOwner}}}},
             "text":"shorter hook please","reply_to_message":{"message_id":11,"text":"What should change?\n\n#pack:{{{pack:N}}}"} } }
            """;
        var req = new HttpRequestMessage(HttpMethod.Post, "/api/channels/hooks/telegram") { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        req.Headers.Add("X-Telegram-Bot-Api-Secret-Token", ApiFactory.TelegramSecret);
        Assert.Contains("Handled", await (await factory.CreateClient().SendAsync(req)).Content.ReadAsStringAsync());
        var after = (await owner.GetFromJsonAsync<PackLite>(Url(ws, pack)))!.Drafts.Single(d => d.Channel == "linkedin");
        Assert.Equal((before + 1, "rewrite"), (after.Version, after.Origin));
    }
}
