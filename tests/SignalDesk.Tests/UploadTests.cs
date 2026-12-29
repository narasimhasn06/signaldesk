using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Web;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SignalDesk.Core.Content;
using SignalDesk.Core.Domain;
using SignalDesk.Infrastructure.Channels;
using SignalDesk.Infrastructure.Content;
using SignalDesk.Infrastructure.Media;
using SignalDesk.Infrastructure.Metrics;
using SignalDesk.Infrastructure.Persistence;
using SignalDesk.Infrastructure.Seed;

namespace SignalDesk.Tests;

/// <summary>Day 13: reading a project's text file, the rules, and the signed address the browser sends the video to.</summary>
public class UploadRulesTests
{
    // Shortened from a real upload-pack.md.
    private const string Pack = """
        # Upload pack — GPT-6.3 Astra (Reel / Short, 64 s, 1080×1920)

        Video: `SignalDesk-Reel.mp4` · Cover: `SignalDesk-Reel-cover.jpg`

        ## YouTube Shorts (@narasimha-automation)
        **Title** (≤100 chars):
        GPT-6.3 Astra can work 24 hours on ONE task 🤯 #shorts

        **Description:**
        It can keep working on a single request for hours.
        • Kernel-writing score 60.8% → 76.5%
        Source: OpenAI

        Would you let an AI work for a whole day? 👇

        #AI #OpenAI

        Settings: Made for kids → No · Altered or synthetic content → **Yes** · Category: Science & Technology

        ## Instagram Reel (@narasimha.automation)
        **Caption:**
        24 hours on ONE task 🤯

        💲 Same API price: $8 in / $40 out
        #ai #openai

        Settings: cover = cover.jpg · turn on **AI label**

        ## Source
        OpenAI announcement, 11 December 2026.
        """;

    [Fact]
    public void Reads_a_real_upload_pack()
    {
        var t = UploadText.Read(Pack);
        Assert.Equal("GPT-6.3 Astra can work 24 hours on ONE task 🤯 #shorts", t.Title);
        Assert.StartsWith("It can keep working", t.Description);
        Assert.Contains("Source: OpenAI", t.Description);
        Assert.EndsWith("#AI #OpenAI", t.Description);
        Assert.StartsWith("24 hours on ONE task 🤯\n\n💲 Same API price: $8", t.Caption);
        Assert.EndsWith("#ai #openai", t.Caption);
        Assert.Null(t.PinnedComment);
        Assert.Null(t.Tags);
        Assert.Equal("One line title 🤯 #shorts", UploadText.Read("## YouTube\n**Title:** One line title 🤯 #shorts").Title);
    }

    [Fact]
    public void Reads_a_cartoon_pack_with_a_list_of_titles()
    {
        var t = UploadText.Read("""
            # The Potato Heist

            ## Titles
            1. **He Guarded Potatoes So People Would Steal Them** (score 84)
            2. The Potato Trick That Fed France — 79/100

            ## Description
            He put soldiers around a potato field. True story.
            #Shorts #history #funnyhistory

            ## Tags
            history, funny history, `potato`, #france, History

            ## Pinned comment
            Would you have stolen one? 🥔

            ## Instagram caption
            Guarded by day, robbed by night.
            Follow @yesteroops.nm for more funny history
            #history #reels
            """);
        Assert.Equal("He Guarded Potatoes So People Would Steal Them", t.Title);
        Assert.EndsWith("#funnyhistory", t.Description);
        Assert.Equal(["history", "funny history", "potato", "france"], t.Tags);
        Assert.Equal("Would you have stolen one? 🥔", t.PinnedComment);
        Assert.StartsWith("Guarded by day", t.Caption);
        Assert.Equal(new UploadTexts(null, null, null, null, null), UploadText.Read("Just some notes without labels."));
        Assert.Null(UploadText.Read(null).Title);
    }

    [Fact]
    public void Reads_the_playlist_that_the_text_file_names()
    {
        var t = UploadText.Read("## Instagram caption\nCap\n\n## Playlist\n🐀 Plans That Backfired (a slow, careful plan)\n\n## Thumbnail\nthumb.jpg");
        Assert.Equal("🐀 Plans That Backfired (a slow, careful plan)", t.Playlist);
        Assert.Equal("Cap", t.Caption);
        Assert.Null(UploadText.Read("## Title\nNo list here").Playlist);
    }

    [Theory]
    [InlineData("## Title options (vidIQ score)\n1. Why This Country Had A 30 Day February #history #shorts (97) ← CHOSEN\n2. The Day That Never Existed (94)", "Why This Country Had A 30 Day February #history #shorts")]
    [InlineData("## Titles\n1. First one (97)\n2. **Second one** (90) ← CHOSEN\n3. Third", "Second one")]
    [InlineData("## Titles\n1. First one (97)\n2. Second one (picked)", "Second one")]
    [InlineData("## Titles\n1. What the king had chosen (97)\n2. Other", "What the king had chosen")]
    public void Takes_the_title_that_is_marked_as_chosen(string pack, string title) => Assert.Equal(title, UploadText.Read(pack).Title);

    [Fact]
    public void The_browser_gets_the_same_signed_address_that_the_AWS_library_makes()
    {
        // Expected value from botocore's S3SigV4QueryAuth with the same made-up keys.
        Assert.Equal("https://acc.r2.cloudflarestorage.com/media/uploads/ab/video.mp4?X-Amz-Algorithm=AWS4-HMAC-SHA256&X-Amz-Credential=AK%2F20261227%2Fauto%2Fs3%2Faws4_request"
            + "&X-Amz-Date=20261227T120000Z&X-Amz-Expires=3600&X-Amz-SignedHeaders=content-type%3Bhost&X-Amz-Signature=50fc025f702a82d10517406a01db2080b079489f3f287a53dcc050813d3f21ba",
            R2Storage.Presign("PUT", "acc.r2.cloudflarestorage.com", "/media/uploads/ab/video.mp4", "video/mp4", "AK", "SK", new DateTime(2026, 12, 27, 12, 0, 0, DateTimeKind.Utc), TimeSpan.FromHours(1)));
    }

    [Fact]
    public void Says_what_is_missing_for_each_channel()
    {
        var u = new Upload { FileName = "a.mp4" };
        Assert.Contains("hasn't arrived", Assert.Single(UploadRules.Problems(u, ContentChannel.YouTube)));
        (u.Ready, u.DurationSeconds, u.Width, u.Height, u.Bytes) = (true, 64, 1080, 1920, 1000);
        Assert.Equal(2, UploadRules.Problems(u, ContentChannel.YouTube).Count);
        (u.AiContent, u.Title) = (false, "T");
        Assert.Empty(UploadRules.Problems(u, ContentChannel.YouTube));
        u.Bytes = 301L * 1024 * 1024;
        Assert.Contains(UploadRules.Problems(u, ContentChannel.Instagram), p => p.Contains("300 MB"));
        Assert.True(UploadRules.IsShort(u));
        u.DurationSeconds = 200;
        Assert.False(UploadRules.IsShort(u));
        (u.DurationSeconds, u.Width, u.Height) = (60, 1920, 1080);
        Assert.False(UploadRules.IsShort(u));
        u.ToInstagram = true;
        Assert.Contains(UploadRules.Hints(u), h => h.Contains("wide"));
        Assert.Equal(("video/mp4", "video/quicktime", null), (UploadRules.VideoType("A.MP4"), UploadRules.VideoType("a.mov"), UploadRules.VideoType("a.exe")));

        // What YouTube gets: the owner's words as they are, private until the publish time.
        u.MadeForKids = true;
        var at = new DateTime(2027, 1, 2, 3, 0, 0, DateTimeKind.Utc);
        var m = UploadRules.YouTube(u, "en", at);
        Assert.Equal(("T", "private", at, false, true), (m.Title, m.Privacy, m.PublishAt, m.ContainsSyntheticMedia, m.MadeForKids));
        Assert.DoesNotContain("#Shorts", m.Description);
    }
}

/// <summary>Day 13: a finished video goes from the browser to R2, gets its texts, and one approval sends it to YouTube and Instagram.</summary>
[Collection(ApiCollection.Name)]
public class UploadApiTests(ApiFactory factory)
{
    private sealed record ChannelLite(string Channel, string State, string? Account, List<string> Problems, string? Note, string? Url, string? StudioUrl, DateTime? At, DateTime? PublicAt, string? Privacy, Guid? ScheduleId, string? Thumbnail);
    private sealed record UploadLite(Guid Id, string FileName, bool Ready, long Bytes, double DurationSeconds, bool IsShort, string? VideoUrl, string? ThumbnailUrl, string Title, string CategoryId, bool? AiContent,
        bool MadeForKids, string? PlaylistId, bool CanEdit, List<ChannelLite> Channels);
    private sealed record ActionLite(string Message, UploadLite? Upload, string? UploadUrl, string? ContentType, string? Warning);
    private sealed record ListLite(List<UploadLite> Uploads, bool CanEdit, bool CanApprove, string? NotHere, long MaxBytes);
    private sealed record ItemLite(Guid? ScheduleId, Guid? PackId, Guid? UploadId, string TopicTitle, string Channel, DateTime At, string Status, string? Url, string? Note, bool CanCancel);
    private sealed record CalendarLite(List<ItemLite> Items);

    private const string Ws = DemoSeeder.NarasimhaSn;
    private const string Base = $"/api/workspaces/{Ws}/uploads";

    private static ChannelLite Of(UploadLite u, string channel) => u.Channels.Single(c => c.Channel == channel);

    private static object Fields(string title = "He guarded potatoes", string caption = "Guarded by day. #history", bool youTube = true, bool instagram = true, string privacy = "public", bool? ai = false, string? playlist = FakeYouTube.PlaylistId) => new
    {
        title, description = "True story.\r\n#Shorts", tags = new[] { "history", "#potato", "History" }, playlistId = playlist, playlistTitle = "Funny", categoryId = "24", madeForKids = false,
        privacy, aiContent = ai, toYouTube = youTube, toInstagram = instagram, caption, shareToFeed = true, pinnedComment = "Would you steal one?",
    };

    private async Task ConnectAsync(HttpClient owner)
    {
        (await owner.PostAsync($"/api/workspaces/{Ws}/channels/instagram/connect", null)).EnsureSuccessStatusCode();
        var start = await owner.PostAsync($"/api/workspaces/{Ws}/channels/youtube/connect", null);
        var url = new Uri((await start.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("url").GetString()!);
        var state = HttpUtility.ParseQueryString(url.Query)["state"]!;
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        client.DefaultRequestHeaders.Authorization = owner.DefaultRequestHeaders.Authorization;
        foreach (var c in owner.DefaultRequestHeaders.Where(h => h.Key == "Cookie")) client.DefaultRequestHeaders.TryAddWithoutValidation(c.Key, c.Value);
        var back = await client.GetAsync($"/api/channels/youtube/callback?code={FakeYouTube.Code}&state={Uri.EscapeDataString(state)}");
        Assert.Contains("youtube=connected", back.Headers.Location!.ToString());
        factory.Instagram.QuotaUsed = 0;
    }

    private async Task<T> InAsync<T>(Func<IServiceProvider, Task<T>> work)
    {
        using var scope = factory.Services.CreateScope();
        return await work(scope.ServiceProvider);
    }

    private Task RunSchedulerAsync() => InAsync(async s => await s.GetRequiredService<ScheduleService>().RunDueAsync(CancellationToken.None));

    private Task FollowUpAsync() => InAsync(s => s.GetRequiredService<ThumbnailFollowUp>().RunAsync(CancellationToken.None));

    private static async Task<ActionLite> OkAsync(HttpResponseMessage res)
    {
        Assert.True(res.IsSuccessStatusCode, await res.Content.ReadAsStringAsync());
        return (await res.Content.ReadFromJsonAsync<ActionLite>())!;
    }

    private static async Task<string> RefusedAsync(HttpResponseMessage res)
    {
        Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
        return (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("detail").GetString()!;
    }

    /// <summary>Adds a video the way the page does: a card, the file straight to storage, "it has arrived", the texts.</summary>
    private async Task<UploadLite> AddAsync(HttpClient owner, object? fields = null)
    {
        var created = await OkAsync(await owner.PostAsJsonAsync(Base, new { fileName = $"potato-{Guid.NewGuid():N}.mp4", bytes = 9 }));
        Assert.Equal("video/mp4", created.ContentType);
        var key = new Uri(created.UploadUrl!).AbsolutePath.TrimStart('/');
        Assert.StartsWith("uploads/", key);
        Assert.False(created.Upload!.Ready);
        factory.Storage.Files[key] = ("fake data"u8.ToArray(), "video/mp4");
        await OkAsync(await owner.PostAsync($"{Base}/{created.Upload.Id}/arrived", null));
        return (await OkAsync(await owner.PutAsJsonAsync($"{Base}/{created.Upload.Id}", fields ?? Fields()))).Upload!;
    }

    private static async Task<UploadLite> GetAsync(HttpClient owner, Guid id) => (await owner.GetFromJsonAsync<ListLite>(Base))!.Uploads.Single(u => u.Id == id);

    [Fact]
    public async Task One_approval_sends_a_video_to_both_channels_once()
    {
        var owner = await factory.SignedInClientAsync(DemoSeeder.OwnerEmail);
        await ConnectAsync(owner);
        var u = await AddAsync(owner);
        Assert.True(u.Ready && u.IsShort);
        Assert.All(u.Channels, c => Assert.Equal("Ready", c.State));

        // A thumbnail of its own.
        var thumb = await (await owner.PostAsync($"{Base}/{u.Id}/thumbnail", null)).Content.ReadFromJsonAsync<JsonElement>();
        var key = thumb.GetProperty("key").GetString()!;
        Assert.Contains("didn't arrive", await RefusedAsync(await owner.PostAsJsonAsync($"{Base}/{u.Id}/thumbnail/arrived", new { key })));
        Assert.Contains("isn't this video's", await RefusedAsync(await owner.PostAsJsonAsync($"{Base}/{u.Id}/thumbnail/arrived", new { key = "final/other/thumbnail.jpg" })));
        factory.Storage.Files[key] = ("jpeg"u8.ToArray(), "image/jpeg");
        Assert.EndsWith(key, (await OkAsync(await owner.PostAsJsonAsync($"{Base}/{u.Id}/thumbnail/arrived", new { key }))).Upload!.ThumbnailUrl);

        await FollowUpAsync();   // pictures other tests left waiting
        var (starts, containers, thumbs, playlists) = (factory.YouTube.UploadStarts.Count(), factory.Instagram.Containers.Count(), factory.YouTube.Thumbnails.Count(), factory.YouTube.PlaylistInserts.Count());
        var approved = await OkAsync(await owner.PostAsJsonAsync($"{Base}/{u.Id}/approve", new { }));
        Assert.StartsWith("Approved: it is going out now", approved.Message);
        Assert.All(approved.Upload!.Channels, c => Assert.Equal("Scheduled", c.State));
        Assert.False(approved.Upload.CanEdit);
        // Approved twice, edited or removed while it is on its way: refused.
        await RefusedAsync(await owner.PostAsJsonAsync($"{Base}/{u.Id}/approve", new { }));
        await RefusedAsync(await owner.PutAsJsonAsync($"{Base}/{u.Id}", Fields("Other")));
        await RefusedAsync(await owner.DeleteAsync($"{Base}/{u.Id}"));

        await RunSchedulerAsync();
        var done = await GetAsync(owner, u.Id);
        Assert.All(done.Channels, c => Assert.Equal("Published", c.State));
        Assert.Equal($"https://youtube.com/shorts/{FakeYouTube.VideoId}", Of(done, "youtube").Url);
        Assert.Equal(("public", FakeInstagram.Permalink), (Of(done, "youtube").Privacy, Of(done, "instagram").Url));

        var start = Assert.Single(factory.YouTube.UploadStarts.Skip(starts));
        Assert.Equal("9", start.UploadLength);
        Assert.Equal(9, factory.YouTube.UploadPuts.Last().Bytes);
        var body = JsonDocument.Parse(start.Body).RootElement;
        Assert.Equal(("He guarded potatoes", "24"), (body.GetProperty("snippet").GetProperty("title").GetString(), body.GetProperty("snippet").GetProperty("categoryId").GetString()));
        Assert.Equal(["history", "potato"], body.GetProperty("snippet").GetProperty("tags").EnumerateArray().Select(t => t.GetString()));
        Assert.Equal((thumbs, playlists + 1), (factory.YouTube.Thumbnails.Count(), factory.YouTube.PlaylistInserts.Count()));

        // The thumbnail waits until YouTube has processed the video, and is then sent once.
        Assert.Equal("Waiting", Of(done, "youtube").Thumbnail);
        factory.YouTube.Processing = "processing";
        await FollowUpAsync();
        Assert.Equal(thumbs, factory.YouTube.Thumbnails.Count());
        factory.YouTube.Processing = "succeeded";
        await FollowUpAsync();
        await FollowUpAsync();
        Assert.Equal(thumbs + 1, factory.YouTube.Thumbnails.Count());
        Assert.Equal("Set", Of(await GetAsync(owner, u.Id), "youtube").Thumbnail);
        // Asked for again, and YouTube can't use the video: said plainly, no endless tries.
        Assert.Equal("Waiting", Of((await OkAsync(await owner.PostAsync($"{Base}/{u.Id}/thumbnail/again", null))).Upload!, "youtube").Thumbnail);
        factory.YouTube.Processing = "failed";
        await FollowUpAsync();
        factory.YouTube.Processing = "succeeded";
        Assert.Equal("NotSet", Of(await GetAsync(owner, u.Id), "youtube").Thumbnail);
        var reel = Assert.Single(factory.Instagram.Containers.Skip(containers)).Form;
        Assert.Equal(("REELS", "Guarded by day. #history"), (reel["media_type"], reel["caption"]));
        Assert.EndsWith(key, reel["cover_url"]);
        Assert.NotEqual("true", reel.GetValueOrDefault("is_ai_generated"));

        // Nothing goes twice, and a published card stays.
        Assert.Contains("already published", await RefusedAsync(await owner.PostAsJsonAsync($"{Base}/{u.Id}/approve", new { })));
        await RefusedAsync(await owner.DeleteAsync($"{Base}/{u.Id}"));
        await RunSchedulerAsync();
        Assert.Equal(starts + 1, factory.YouTube.UploadStarts.Count());

        // The calendar and the numbers know it by its title; Echo's own count doesn't take it.
        var cal = (await owner.GetFromJsonAsync<CalendarLite>($"/api/workspaces/{Ws}/calendar"))!.Items.Where(i => i.UploadId == u.Id).ToList();
        Assert.Equal(2, cal.Count);
        Assert.All(cal, i => Assert.Equal(("He guarded potatoes", "Done", (Guid?)null), (i.TopicTitle, i.Status, i.PackId)));
        var posts = await InAsync(async s =>
        {
            var w = await s.GetRequiredService<SignalDeskDbContext>().Workspaces.AsNoTracking().SingleAsync(x => x.Slug == Ws);
            return await s.GetRequiredService<MetricsDesk>().PostsAsync(w, DateTime.UtcNow.AddHours(-1), DateTime.UtcNow.AddHours(1), CancellationToken.None);
        });
        Assert.Contains(posts, p => p.PackId is null && p.Title == "He guarded potatoes");

        // The next video starts with this one's lasting choices.
        var next = (await OkAsync(await owner.PostAsJsonAsync(Base, new { fileName = "next.mp4", bytes = 5 }))).Upload!;
        Assert.Equal(("24", false, FakeYouTube.PlaylistId), (next.CategoryId, next.AiContent, next.PlaylistId));
    }

    [Fact]
    public async Task A_time_uploads_to_YouTube_now_as_private_and_keeps_Instagram_waiting()
    {
        var owner = await factory.SignedInClientAsync(DemoSeeder.OwnerEmail);
        await ConnectAsync(owner);
        var u = await AddAsync(owner, Fields("For tomorrow"));
        var at = DateTime.UtcNow.Date.AddDays(1).AddHours(13);
        await RefusedAsync(await owner.PostAsJsonAsync($"{Base}/{u.Id}/approve", new { at = DateTime.UtcNow.AddHours(-2) }));
        await OkAsync(await owner.PostAsJsonAsync($"{Base}/{u.Id}/approve", new { at }));
        var containers = factory.Instagram.Containers.Count();
        await RunSchedulerAsync();

        var status = JsonDocument.Parse(factory.YouTube.UploadStarts.Last().Body).RootElement.GetProperty("status");
        Assert.Equal("private", status.GetProperty("privacyStatus").GetString());
        Assert.Equal(at, status.GetProperty("publishAt").GetDateTime().ToUniversalTime());
        var waiting = await GetAsync(owner, u.Id);
        Assert.Equal(("Published", "private", (DateTime?)at), (Of(waiting, "youtube").State, Of(waiting, "youtube").Privacy, Of(waiting, "youtube").At));
        Assert.Equal(("Scheduled", (DateTime?)at), (Of(waiting, "instagram").State, Of(waiting, "instagram").At));
        Assert.Equal(containers, factory.Instagram.Containers.Count());

        // Both stand on the calendar at that time.
        var cal = (await owner.GetFromJsonAsync<CalendarLite>($"/api/workspaces/{Ws}/calendar?from={at.AddHours(-1):O}&to={at.AddHours(1):O}"))!.Items.Where(i => i.UploadId == u.Id).ToList();
        Assert.Equal(2, cal.Count);
        Assert.All(cal, i => Assert.Equal((at, "Scheduled"), (i.At, i.Status)));

        // Cancel Instagram: the card can be changed again, and Instagram approved alone.
        await OkAsync(await owner.DeleteAsync($"{Base}/{u.Id}/schedule/{Of(waiting, "instagram").ScheduleId}"));
        var free = await GetAsync(owner, u.Id);
        Assert.Equal(("Ready", true), (Of(free, "instagram").State, free.CanEdit));
        var starts = factory.YouTube.UploadStarts.Count();
        await OkAsync(await owner.PostAsJsonAsync($"{Base}/{u.Id}/approve", new { }));
        await RunSchedulerAsync();
        Assert.Equal((starts, containers + 1), (factory.YouTube.UploadStarts.Count(), factory.Instagram.Containers.Count()));
    }

    [Fact]
    public async Task Cancel_both_takes_the_time_off_at_YouTube_too()
    {
        var owner = await factory.SignedInClientAsync(DemoSeeder.OwnerEmail);
        await ConnectAsync(owner);
        var u = await AddAsync(owner, Fields("Second thoughts"));
        await RefusedAsync(await owner.DeleteAsync($"{Base}/{u.Id}/schedule"));       // nothing waits yet
        var at = DateTime.UtcNow.Date.AddDays(1).AddHours(13);
        await OkAsync(await owner.PostAsJsonAsync($"{Base}/{u.Id}/approve", new { at }));
        await RunSchedulerAsync();
        factory.YouTube.PublishAt = at.ToString("O");
        try
        {
            var done = await OkAsync(await owner.DeleteAsync($"{Base}/{u.Id}/schedule"));
            Assert.StartsWith("Cancelled: nothing goes public on Instagram or YouTube.", done.Message);
        }
        finally { factory.YouTube.PublishAt = null; }
        var sent = JsonDocument.Parse(factory.YouTube.Updates.Last().Body).RootElement;
        Assert.Equal(FakeYouTube.VideoId, sent.GetProperty("id").GetString());
        Assert.Equal("private", sent.GetProperty("status").GetProperty("privacyStatus").GetString());
        Assert.True(sent.GetProperty("status").GetProperty("containsSyntheticMedia").GetBoolean());     // the AI label survives
        Assert.False(sent.GetProperty("status").TryGetProperty("publishAt", out _));
        var after = await GetAsync(owner, u.Id);
        Assert.Equal(("Published", "private", (DateTime?)null), (Of(after, "youtube").State, Of(after, "youtube").Privacy, Of(after, "youtube").At));
        Assert.Equal("Ready", Of(after, "instagram").State);
        await RefusedAsync(await owner.DeleteAsync($"{Base}/{u.Id}/schedule"));
    }

    [Fact]
    public async Task A_channel_that_refuses_can_be_tried_again_alone()
    {
        var owner = await factory.SignedInClientAsync(DemoSeeder.OwnerEmail);
        await ConnectAsync(owner);
        var u = await AddAsync(owner, Fields("Half", "FAILME caption", privacy: "unlisted"));
        await OkAsync(await owner.PostAsJsonAsync($"{Base}/{u.Id}/approve", new { }));
        await RunSchedulerAsync();
        var half = await GetAsync(owner, u.Id);
        Assert.Equal(("Published", "unlisted", "Failed"), (Of(half, "youtube").State, Of(half, "youtube").Privacy, Of(half, "instagram").State));
        Assert.Contains("2207026", Of(half, "instagram").Note);

        var starts = factory.YouTube.UploadStarts.Count();
        await OkAsync(await owner.PutAsJsonAsync($"{Base}/{u.Id}", Fields("Half", "A good caption")));
        await OkAsync(await owner.PostAsJsonAsync($"{Base}/{u.Id}/approve", new { }));
        await RunSchedulerAsync();
        Assert.Equal("Published", Of(await GetAsync(owner, u.Id), "instagram").State);
        Assert.Equal(starts, factory.YouTube.UploadStarts.Count());
    }

    [Fact]
    public async Task Missing_texts_other_people_and_fictional_workspaces_are_refused()
    {
        var owner = await factory.SignedInClientAsync(DemoSeeder.OwnerEmail);
        await ConnectAsync(owner);
        Assert.Contains("MP4 or MOV", await RefusedAsync(await owner.PostAsJsonAsync(Base, new { fileName = "a.exe", bytes = 5 })));
        Assert.Contains("500 MB", await RefusedAsync(await owner.PostAsJsonAsync(Base, new { fileName = "a.mp4", bytes = 600L * 1024 * 1024 })));
        var created = await OkAsync(await owner.PostAsJsonAsync(Base, new { fileName = "same.mp4", bytes = 7 }));
        Assert.Null(created.Warning);
        Assert.Contains("didn't arrive", await RefusedAsync(await owner.PostAsync($"{Base}/{created.Upload!.Id}/arrived", null)));
        Assert.NotNull((await OkAsync(await owner.PostAsJsonAsync(Base, new { fileName = "same.mp4", bytes = 7 }))).Warning);

        var u = await AddAsync(owner, Fields(title: "", caption: "", ai: null));
        Assert.All(u.Channels, c => Assert.Equal("NotReady", c.State));
        Assert.Contains("AI label", await RefusedAsync(await owner.PostAsJsonAsync($"{Base}/{u.Id}/approve", new { })));
        Assert.Contains("100", await RefusedAsync(await owner.PutAsJsonAsync($"{Base}/{u.Id}", Fields(new string('t', 101)))));
        await RefusedAsync(await owner.PutAsJsonAsync($"{Base}/{u.Id}", Fields(privacy: "secret")));
        await OkAsync(await owner.PutAsJsonAsync($"{Base}/{u.Id}", Fields(youTube: false, instagram: false)));
        Assert.Contains("Choose", await RefusedAsync(await owner.PostAsJsonAsync($"{Base}/{u.Id}/approve", new { })));

        // Removing takes the file too.
        var files = factory.Storage.Files.Keys.Count(k => k.Contains(u.Id.ToString("N")));
        Assert.Equal(1, files);
        await OkAsync(await owner.DeleteAsync($"{Base}/{u.Id}"));
        Assert.DoesNotContain(factory.Storage.Files.Keys, k => k.Contains(u.Id.ToString("N")));

        Assert.Contains("fictional", await RefusedAsync(await owner.PostAsJsonAsync($"/api/workspaces/{DemoSeeder.Dhruvika}/uploads", new { fileName = "a.mp4", bytes = 5 })));
        Assert.NotNull((await owner.GetFromJsonAsync<ListLite>($"/api/workspaces/{DemoSeeder.Dhruvika}/uploads"))!.NotHere);
        var viewer = await factory.SignedInClientAsync(DemoSeeder.ViewerEmail);
        Assert.Equal(HttpStatusCode.NotFound, (await viewer.GetAsync(Base)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PostAsJsonAsync($"/api/workspaces/{DemoSeeder.KoduLabs}/uploads", new { fileName = "a.mp4", bytes = 5 })).StatusCode);

        var texts = await (await owner.PostAsJsonAsync($"{Base}/read-text", new { text = "## Titles\n1. A title (90)\n## Pinned comment\nHello?" })).Content.ReadFromJsonAsync<UploadTexts>();
        Assert.Equal(("A title", "Hello?"), (texts!.Title, texts.PinnedComment));
    }
}
