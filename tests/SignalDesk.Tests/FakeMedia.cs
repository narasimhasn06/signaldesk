using System.Collections.Concurrent;
using System.Net;
using System.Text;
using SignalDesk.Infrastructure.Media;

namespace SignalDesk.Tests;

/// <summary>
/// Day 6: stands in for ElevenLabs. Text to speech answers with a tiny "mp3" and timings (an unknown voice gets a 404,
/// like the real API), lip sync starts a job that is done on the first status check, and the subscription endpoint
/// counts up the characters spoken. Every request is recorded.
/// </summary>
public sealed class FakeElevenLabs : HttpMessageHandler
{
    public const string BadVoice = "voice-that-does-not-exist";
    public sealed record Call(string Method, string Path, string Body, string? Key);
    public ConcurrentQueue<Call> Calls { get; } = new();
    private long used = 1000;

    public IEnumerable<Call> Speech => Calls.Where(c => c.Path.StartsWith("/v1/text-to-speech/", StringComparison.Ordinal));
    public IEnumerable<Call> Lipsyncs => Calls.Where(c => c.Method == "POST" && c.Path == "/v1/lipsync");

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
        var path = request.RequestUri!.AbsolutePath;
        Calls.Enqueue(new Call(request.Method.Method, path, body, request.Headers.TryGetValues("xi-api-key", out var k) ? k.First() : null));

        if (path.StartsWith("/v1/text-to-speech/", StringComparison.Ordinal))
        {
            var voice = path.Split('/')[3];
            if (voice == BadVoice) return Json(HttpStatusCode.NotFound, """{"detail":{"status":"voice_not_found","message":"A voice with the voice_id was not found."}}""");
            Interlocked.Add(ref used, body.Length);
            var audio = Convert.ToBase64String(Encoding.ASCII.GetBytes("ID3fake-mp3"));
            return Json(HttpStatusCode.OK, "{\"audio_base64\":\"" + audio + "\",\"alignment\":{\"characters\":[\"H\",\"i\"],\"character_start_times_seconds\":[0,0.2],\"character_end_times_seconds\":[0.2,3.6]}}");
        }
        if (path == "/v1/lipsync" && request.Method == HttpMethod.Post)
            return Json(HttpStatusCode.OK, $$"""{"lipsync_id":"job-{{Guid.NewGuid():N}}","status":"pending"}""");
        if (path.StartsWith("/v1/lipsync/", StringComparison.Ordinal))
            return Json(HttpStatusCode.OK, """{"status":"completed","outputs":{"synced_video":"https://cdn.elevenlabs.test/out/face.mp4"}}""");
        if (path == "/out/face.mp4")
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Encoding.ASCII.GetBytes("fake-mp4-face")) };
        if (path == "/v1/user/subscription")
            return Json(HttpStatusCode.OK, $$"""{"character_count":{{Interlocked.Read(ref used)}},"character_limit":30000}""");
        return new HttpResponseMessage(HttpStatusCode.NotFound);
    }

    private static HttpResponseMessage Json(HttpStatusCode code, string body) =>
        new(code) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
}

/// <summary>Keeps the files a render stores in memory instead of R2.</summary>
public sealed class FakeStorage : IMediaStorage
{
    public ConcurrentDictionary<string, (byte[] Bytes, string ContentType)> Files { get; } = new();
    public bool IsConfigured => true;
    public Task<string> PutAsync(string key, byte[] content, string contentType, CancellationToken ct)
    {
        Files[key] = (content, contentType);
        return Task.FromResult($"https://media.test/{key}");
    }

    public Task<byte[]> GetAsync(string key, CancellationToken ct) =>
        Files.TryGetValue(key, out var f) ? Task.FromResult(f.Bytes) : throw new ProviderException($"R2 download of {key} failed: HTTP 404", 404);
    public string PublicUrl(string key) => $"https://media.test/{key}";
    public string UploadUrl(string key, string contentType, TimeSpan life) => $"https://r2.test/{key}?type={Uri.EscapeDataString(contentType)}";
    public Task<long?> SizeAsync(string key, CancellationToken ct) => Task.FromResult(Files.TryGetValue(key, out var f) ? f.Bytes.LongLength : (long?)null);
    public async Task<(Stream Content, long Bytes)> OpenAsync(string key, CancellationToken ct)
    {
        var bytes = await GetAsync(key, ct);
        return (new MemoryStream(bytes), bytes.LongLength);
    }
    public Task DeleteAsync(string key, CancellationToken ct)
    {
        Files.TryRemove(key, out _);
        return Task.CompletedTask;
    }
}

/// <summary>ffprobe/ffmpeg stand-in: every base clip is 60 s long and a trim writes a small file.</summary>
public sealed class FakeVideoTools : IVideoTools
{
    public ConcurrentQueue<(string Source, double Start, double Length)> Trims { get; } = new();
    /// <summary>Day 7: every ffmpeg run of the composer (cards and the final encode).</summary>
    public ConcurrentQueue<IReadOnlyList<string>> Runs { get; } = new();

    public async Task RunFfmpegAsync(IReadOnlyList<string> args, CancellationToken ct)
    {
        Runs.Enqueue(args);
        var output = args[^1];
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        await File.WriteAllBytesAsync(output, Encoding.ASCII.GetBytes("fake " + Path.GetFileName(output)), ct);
    }
    public VideoInfo Info { get; set; } = new(64, 1080, 1920);
    public Task<VideoInfo> ProbeAsync(string pathOrUrl, CancellationToken ct) => Task.FromResult(Info);
    public Task<double> DurationAsync(string path, CancellationToken ct) => Task.FromResult(60.0);
    public async Task TrimAsync(string source, double start, double length, string target, CancellationToken ct)
    {
        Trims.Enqueue((Path.GetFileName(source), start, length));
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        await File.WriteAllBytesAsync(target, Encoding.ASCII.GetBytes("trimmed"), ct);
    }
}
