using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SignalDesk.Core.Domain;
using SignalDesk.Infrastructure.Media;
using SignalDesk.Infrastructure.Persistence;
using SignalDesk.Infrastructure.Seed;

namespace SignalDesk.Tests;

/// <summary>Day 6: rendering a pack's Short script into voice (and, for the real presenter, lip-synced face clips).</summary>
[Collection(ApiCollection.Name)]
public class MediaApiTests(ApiFactory factory)
{
    public sealed record AssetBody(string Part, string Kind, string Url, double DurationSeconds, long Bytes);
    public sealed record CostBody(string Item, double Units, string Unit, long Credits, decimal EstimatedUsd);
    public sealed record RenderBody(Guid Id, string Status, string Step, string Engine, string VoiceId, string? BaseClip, int DraftVersion,
        string? Error, long? MeasuredCredits, long EstimatedCredits, decimal EstimatedUsd, List<AssetBody> Assets, List<CostBody> Costs);
    public sealed record CompositionBody(Guid Id, Guid RenderId, string Status, string Step, string? Error, string? Url, string? ThumbnailUrl,
        double DurationSeconds, long Bytes, string? Music, int DraftVersion);
    public sealed record RenderListBody(List<RenderBody> Renders, bool CanRender, string? Problem, string Engine, long TotalCredits, decimal TotalUsd,
        List<CompositionBody> Compositions, bool CanCompose);
    public sealed record PresenterBody(string VoiceId, string AvatarEngine, List<string> BaseClips, List<string> Pronunciations,
        List<string> AvailableClips, bool CanEdit, string? Problem, bool Fictional, string ShortLanguage, string AccentColor);
    private sealed record TopicLite(Guid Id, string Status);
    private sealed record TopicsLite(List<TopicLite> Topics);
    private sealed record PackLite(Guid Id, string Status);
    private sealed record ActionLite(string Message, PackLite Pack);
    private sealed record PackListLite(List<PackLite> Packs);

    private static async Task<Guid> PackAsync(HttpClient owner, string ws)
    {
        (await owner.PostAsync($"/api/workspaces/{ws}/shifts", null)).EnsureSuccessStatusCode();
        var topics = (await owner.GetFromJsonAsync<TopicsLite>($"/api/workspaces/{ws}/topics"))!;
        var card = topics.Topics.FirstOrDefault(t => t.Status == "Card");
        if (card is null)   // other tests used up the fake news: reuse a pack that isn't published
            return (await owner.GetFromJsonAsync<PackListLite>($"/api/workspaces/{ws}/packs"))!.Packs.First(p => p.Status != "Published").Id;
        (await owner.PostAsync($"/api/workspaces/{ws}/topics/{card.Id}/pick", null)).EnsureSuccessStatusCode();
        var res = await owner.PostAsync($"/api/workspaces/{ws}/topics/{card.Id}/pack", null);
        res.EnsureSuccessStatusCode();
        return (await res.Content.ReadFromJsonAsync<ActionLite>())!.Pack.Id;
    }

    private static async Task ScriptAsync(HttpClient owner, string ws, Guid pack, string body) =>
        (await owner.PutAsJsonAsync($"/api/workspaces/{ws}/packs/{pack}/drafts/script", new { body })).EnsureSuccessStatusCode();

    private const string Script = "Two LLMs just got cheaper.\n\nHere is what changed this week and why small teams should care.\n\nFollow for more.";

    private async Task<RenderListBody> RenderAsync(HttpClient owner, string ws, Guid pack)
    {
        var res = await owner.PostAsync($"/api/workspaces/{ws}/packs/{pack}/render", null);
        Assert.True(res.IsSuccessStatusCode, await res.Content.ReadAsStringAsync());
        using var scope = factory.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<RenderService>().ProcessNextAsync(CancellationToken.None);
        return (await owner.GetFromJsonAsync<RenderListBody>($"/api/workspaces/{ws}/packs/{pack}/renders"))!;
    }

    [Fact]
    public async Task The_real_presenter_gets_voice_for_every_part_and_lip_synced_hook_and_close()
    {
        const string ws = DemoSeeder.NarasimhaSn;
        var owner = await factory.SignedInClientAsync(DemoSeeder.OwnerEmail);
        var presenter = (await owner.GetFromJsonAsync<PresenterBody>($"/api/workspaces/{ws}/presenter"))!;
        Assert.Equal(("99S8Az8ZETlmuUpFeDdW", "Lipsync"), (presenter.VoiceId, presenter.AvatarEngine));
        Assert.Equal(new[] { "base-01.mp4", "base-02.mp4", "base-03.mp4" }, presenter.AvailableClips);
        Assert.Null(presenter.Problem);

        var pack = await PackAsync(owner, ws);
        await ScriptAsync(owner, ws, pack, Script);
        var speechBefore = factory.Eleven.Speech.Count();
        var lipsyncBefore = factory.Eleven.Lipsyncs.Count();
        var list = await RenderAsync(owner, ws, pack);

        var r = list.Renders[0];
        Assert.Equal("Ready", r.Status);
        Assert.Equal("Lipsync", r.Engine);
        Assert.Contains(r.BaseClip, presenter.BaseClips);
        Assert.Equal(3, factory.Eleven.Speech.Count() - speechBefore);
        Assert.Equal(2, factory.Eleven.Lipsyncs.Count() - lipsyncBefore);
        Assert.All(factory.Eleven.Calls.Where(c => c.Path.StartsWith("/v1/", StringComparison.Ordinal)), c => Assert.Equal(ApiFactory.FakeElevenLabsKey, c.Key));
        // Pronunciations were applied before speaking.
        Assert.Contains(factory.Eleven.Speech.TakeLast(3), c => c.Body.Contains("L L Ms", StringComparison.Ordinal));

        Assert.Equal(new[] { "hook:face", "hook:timing", "hook:voice", "body:timing", "body:voice", "close:face", "close:timing", "close:voice" },
            r.Assets.Select(a => $"{a.Part}:{a.Kind}"));
        Assert.All(r.Assets, a => Assert.StartsWith($"https://media.test/raw/{pack:N}/{r.Id:N}/", a.Url));
        Assert.Equal(4.0, r.Assets.Single(a => a.Part == "hook" && a.Kind == "face").DurationSeconds);

        Assert.Equal(540, r.Costs.Single(c => c.Item == "lipsync: hook").Credits);
        Assert.Equal(r.Costs.Sum(c => c.Credits), r.EstimatedCredits);
        Assert.Equal(r.EstimatedCredits, list.TotalCredits);
        Assert.NotNull(r.MeasuredCredits);
        Assert.True(list.CanRender);

        // Day 7: the ready render was queued for composing; the Short is cards + face clips + captions in one encode.
        var queued = Assert.Single(list.Compositions);
        Assert.Equal(("Queued", r.Id), (queued.Status, queued.RenderId));
        var runsBefore = factory.Video.Runs.Count;
        var c = (await ComposeAllAsync(owner, ws, pack)).Compositions[0];
        Assert.Equal("Ready", c.Status);
        Assert.Equal($"https://media.test/final/{pack:N}/{c.Id:N}/short.mp4", c.Url);
        Assert.Equal($"https://media.test/final/{pack:N}/{c.Id:N}/thumbnail.jpg", c.ThumbnailUrl);   // Day 9: the channel-format thumbnail (face + headline)
        Assert.Null(c.Music);                                   // no music folder in tests
        Assert.Equal(16.4, c.DurationSeconds, 2);                // intro 1.5 + hook 4.0 + body 3.9 + close 4.0 + end 3.0
        var runs = factory.Video.Runs.Skip(runsBefore).ToList();
        Assert.Equal(6, runs.Count);                             // intro, one beat card, end, top bar, final, thumbnail (Day 9)
        var final = runs[^2];
        Assert.EndsWith("short.mp4", final[^1]);
        Assert.EndsWith("thumbnail.jpg", runs[^1][^1]);
        Assert.Contains(runs[^1], a => a.EndsWith("face.mp4", StringComparison.Ordinal));   // the thumbnail uses the presenter's face
        var filter = final[final.ToList().IndexOf("-filter_complex") + 1];
        Assert.Contains("subtitles=filename=", filter);
        Assert.Contains("loudnorm=I=-14", filter);
        Assert.Equal(2, final.Count(a => a.EndsWith("-face.mp4", StringComparison.Ordinal)));
        Assert.Contains(final, a => a.EndsWith("/body.mp3", StringComparison.Ordinal));

        // Re-compose: editors may, viewers may not, and no ElevenLabs call is made.
        var speech = factory.Eleven.Calls.Count;
        var again = await owner.PostAsync($"/api/workspaces/{ws}/packs/{pack}/compose", null);
        Assert.True(again.IsSuccessStatusCode, await again.Content.ReadAsStringAsync());
        var after = await ComposeAllAsync(owner, ws, pack);
        Assert.Equal(2, after.Compositions.Count);
        Assert.Equal("Ready", after.Compositions[0].Status);
        Assert.Equal(speech, factory.Eleven.Calls.Count);
    }

    private async Task<RenderListBody> ComposeAllAsync(HttpClient client, string ws, Guid pack)
    {
        using (var scope = factory.Services.CreateScope())
        {
            var composer = scope.ServiceProvider.GetRequiredService<ComposeService>();
            while (await composer.ProcessNextAsync(CancellationToken.None) is not null) { }
        }
        return (await client.GetFromJsonAsync<RenderListBody>($"/api/workspaces/{ws}/packs/{pack}/renders"))!;
    }

    [Fact]
    public async Task A_fictional_workspace_renders_voice_only_in_its_library_voice()
    {
        const string ws = DemoSeeder.Dhruvika;
        var owner = await factory.SignedInClientAsync(DemoSeeder.OwnerEmail);
        var pack = await PackAsync(owner, ws);
        await ScriptAsync(owner, ws, pack, Script);
        var lipsyncBefore = factory.Eleven.Lipsyncs.Count();
        var r = (await RenderAsync(owner, ws, pack)).Renders[0];

        Assert.Equal(("Ready", "VoiceOnly", "3gsg3cxXyFLcGIfNbM6C"), (r.Status, r.Engine, r.VoiceId));
        Assert.Null(r.BaseClip);
        Assert.Equal(lipsyncBefore, factory.Eleven.Lipsyncs.Count());
        Assert.DoesNotContain(r.Assets, a => a.Kind == "face");
        Assert.Contains(factory.Eleven.Speech, c => c.Path.Contains("3gsg3cxXyFLcGIfNbM6C", StringComparison.Ordinal));

        // Day 7: no face, so the hook and close are cards too.
        var runsBefore = factory.Video.Runs.Count;
        var composed = (await ComposeAllAsync(owner, ws, pack)).Compositions[0];
        Assert.Equal("Ready", composed.Status);
        var runs = factory.Video.Runs.Skip(runsBefore).ToList();
        Assert.Contains(runs, a => a[^1].EndsWith("/hook.png", StringComparison.Ordinal));
        Assert.Contains(runs, a => a[^1].EndsWith("/close.png", StringComparison.Ordinal));
        Assert.DoesNotContain(runs[^1], a => a.EndsWith("-face.mp4", StringComparison.Ordinal));

        // Fictional workspaces can't switch to lip sync.
        var bad = await owner.PutAsJsonAsync($"/api/workspaces/{ws}/presenter",
            new { voiceId = "3gsg3cxXyFLcGIfNbM6C", avatarEngine = "Lipsync", baseClips = new[] { "base-01.mp4" }, pronunciations = Array.Empty<string>() });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
    }

    [Fact]
    public async Task A_bad_voice_fails_the_render_and_logs_it()
    {
        const string ws = DemoSeeder.KoduLabs;
        var owner = await factory.SignedInClientAsync(DemoSeeder.OwnerEmail);
        var before = (await owner.GetFromJsonAsync<PresenterBody>($"/api/workspaces/{ws}/presenter"))!;
        (await owner.PutAsJsonAsync($"/api/workspaces/{ws}/presenter",
            new { voiceId = FakeElevenLabs.BadVoice, avatarEngine = "VoiceOnly", baseClips = Array.Empty<string>(), pronunciations = before.Pronunciations, shortLanguage = "en" }))
            .EnsureSuccessStatusCode();
        try
        {
            var pack = await PackAsync(owner, ws);
            await ScriptAsync(owner, ws, pack, Script);
            var r = (await RenderAsync(owner, ws, pack)).Renders[0];
            Assert.Equal("Failed", r.Status);
            Assert.Contains("voice", r.Error, StringComparison.OrdinalIgnoreCase);

            using var scope = factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<SignalDeskDbContext>();
            var log = await db.ActivityLog.Where(a => a.Action == ActivityActions.RenderFailed).OrderByDescending(a => a.Id).FirstAsync();
            Assert.Contains(r.Id.ToString(), log.Details);

            // The validation of the form itself.
            var invalid = await owner.PutAsJsonAsync($"/api/workspaces/{ws}/presenter",
                new { voiceId = "has spaces", avatarEngine = "VoiceOnly", baseClips = Array.Empty<string>(), pronunciations = new[] { "nope" } });
            Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
            var text = await invalid.Content.ReadAsStringAsync();
            Assert.Contains("voiceId", text);
            Assert.Contains("pronunciations", text);
        }
        finally
        {
            (await owner.PutAsJsonAsync($"/api/workspaces/{ws}/presenter",
                new { voiceId = before.VoiceId, avatarEngine = before.AvatarEngine, baseClips = before.BaseClips, pronunciations = before.Pronunciations, shortLanguage = before.ShortLanguage }))
                .EnsureSuccessStatusCode();
        }
    }

    [Fact]
    public async Task Unsupported_script_claims_block_the_render_and_only_the_owner_renders()
    {
        const string ws = DemoSeeder.Dhruvika;
        var owner = await factory.SignedInClientAsync(DemoSeeder.OwnerEmail);
        var pack = await PackAsync(owner, ws);
        await ScriptAsync(owner, ws, pack, "Hook.\n\nIt now runs 93% faster than every rival, says nobody.\n\nFollow for more.");
        var blocked = await owner.PostAsync($"/api/workspaces/{ws}/packs/{pack}/render", null);
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        Assert.Contains("without a source", await blocked.Content.ReadAsStringAsync());

        var editor = await factory.SignedInClientAsync(DemoSeeder.EditorEmail);
        Assert.Equal(HttpStatusCode.Forbidden, (await editor.PostAsync($"/api/workspaces/{ws}/packs/{pack}/render", null)).StatusCode);
        var list = (await editor.GetFromJsonAsync<RenderListBody>($"/api/workspaces/{ws}/packs/{pack}/renders"))!;
        Assert.False(list.CanRender);
        var p = (await editor.GetFromJsonAsync<PresenterBody>($"/api/workspaces/{ws}/presenter"))!;
        Assert.True(p.CanEdit);   // editors may tune voice and pronunciations; they just can't spend credits
        Assert.True(list.CanCompose);
        Assert.NotEqual(HttpStatusCode.Forbidden, (await editor.PostAsync($"/api/workspaces/{ws}/packs/{pack}/compose", null)).StatusCode);
        var demo = await factory.SignedInClientAsync(DemoSeeder.DemoEmail);
        Assert.Equal(HttpStatusCode.Forbidden, (await demo.PostAsync($"/api/workspaces/{ws}/packs/{pack}/compose", null)).StatusCode);

        var viewer = await factory.SignedInClientAsync(DemoSeeder.ViewerEmail);
        var kodu = (await viewer.GetFromJsonAsync<PresenterBody>($"/api/workspaces/{DemoSeeder.KoduLabs}/presenter"))!;
        Assert.False(kodu.CanEdit);
        // Day 7: Kodu Labs' Shorts are in Hindi, so rendering needs Gemini for the translation (no key in tests).
        Assert.Equal(("hi", "#EA580C"), (kodu.ShortLanguage, kodu.AccentColor));
        Assert.Contains("GEMINI_API_KEY", kodu.Problem);
    }
}
