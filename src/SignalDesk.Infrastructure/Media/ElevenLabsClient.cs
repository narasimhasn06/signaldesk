using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Options;
using SignalDesk.Infrastructure.Integrations;

namespace SignalDesk.Infrastructure.Media;

/// <summary>Speech with word timings: the mp3, its length and the character timings (for captions on Day 7).</summary>
public sealed record Speech(byte[] Audio, double DurationSeconds, string TimingJson, int Characters);

public sealed record LipsyncJob(string Status, string? VideoUrl, string? Error);

/// <summary>An ElevenLabs answer that isn't a network hiccup: a wrong voice id, no credits, a refused file.</summary>
public sealed class ProviderException(string message, int? status = null) : Exception(message)
{
    public int? Status { get; } = status;
    /// <summary>429 and 5xx are worth one more try; 4xx answers are not.</summary>
    public bool Retryable => Status is null or 429 or >= 500;
}

/// <summary>The ElevenLabs calls the avatar studio makes: text to speech with timings, Eleven Lipsync, the credit balance.</summary>
public sealed class ElevenLabsClient(IHttpClientFactory http, IOptions<ElevenLabsOptions> options)
{
    public const string HttpClientName = "elevenlabs";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public bool IsConfigured => !string.IsNullOrWhiteSpace(options.Value.ApiKey);
    private string Base => options.Value.BaseUrl.TrimEnd('/');

    public async Task<Speech> SpeakAsync(string voiceId, string text, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post,
            $"{Base}/v1/text-to-speech/{Uri.EscapeDataString(voiceId)}/with-timestamps?output_format=mp3_44100_128")
        {
            Content = JsonContent.Create(new { text, model_id = options.Value.TtsModel }, options: Json),
        };
        using var doc = await SendJsonAsync(req, "text to speech", ct);
        var root = doc.RootElement;
        var audio = Convert.FromBase64String(root.GetProperty("audio_base64").GetString() ?? "");
        var timing = root.TryGetProperty("alignment", out var a) && a.ValueKind == JsonValueKind.Object ? a : default;
        double duration = 0;
        if (timing.ValueKind == JsonValueKind.Object && timing.TryGetProperty("character_end_times_seconds", out var ends)
            && ends.ValueKind == JsonValueKind.Array && ends.GetArrayLength() > 0)
            duration = ends[ends.GetArrayLength() - 1].GetDouble();
        if (audio.Length == 0) throw new ProviderException("ElevenLabs returned no audio.");
        return new Speech(audio, duration, timing.ValueKind == JsonValueKind.Object ? timing.GetRawText() : "{}", text.Length);
    }

    /// <summary>Starts a lip-sync job: the trimmed base clip re-mouthed to the audio. Returns the job id.</summary>
    public async Task<string> StartLipsyncAsync(string videoPath, byte[] audio, string reference, CancellationToken ct)
    {
        using var form = new MultipartFormDataContent();
        await using var video = File.OpenRead(videoPath);
        var videoPart = new StreamContent(video);
        videoPart.Headers.ContentType = new MediaTypeHeaderValue("video/mp4");
        var audioPart = new ByteArrayContent(audio);
        audioPart.Headers.ContentType = new MediaTypeHeaderValue("audio/mpeg");
        form.Add(videoPart, "video_file", "face.mp4");
        form.Add(audioPart, "audio_file", "voice.mp3");
        form.Add(new StringContent(options.Value.LipsyncModel), "model_id");
        form.Add(new StringContent(reference), "reference");
        using var req = new HttpRequestMessage(HttpMethod.Post, $"{Base}/v1/lipsync") { Content = form };
        using var doc = await SendJsonAsync(req, "lip sync", ct);
        return doc.RootElement.TryGetProperty("lipsync_id", out var id) && id.GetString() is { Length: > 0 } s
            ? s : throw new ProviderException("ElevenLabs started no lip-sync job.");
    }

    public async Task<LipsyncJob> GetLipsyncAsync(string jobId, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, $"{Base}/v1/lipsync/{Uri.EscapeDataString(jobId)}");
        using var doc = await SendJsonAsync(req, "lip-sync status", ct);
        var r = doc.RootElement;
        var status = r.TryGetProperty("status", out var s) ? s.GetString() ?? "" : "";
        string? url = r.TryGetProperty("outputs", out var o) && o.ValueKind == JsonValueKind.Object && o.TryGetProperty("synced_video", out var v)
            ? v.GetString() : null;
        string? error = r.TryGetProperty("error", out var e) && e.ValueKind != JsonValueKind.Null ? Short(e.ToString(), 300) : null;
        return new LipsyncJob(status, url, error);
    }

    public async Task<byte[]> DownloadAsync(string url, CancellationToken ct)
    {
        var client = http.CreateClient(HttpClientName);
        using var res = await client.GetAsync(url, ct);
        if (!res.IsSuccessStatusCode) throw new ProviderException($"Download of the lip-synced video failed: HTTP {(int)res.StatusCode}", (int)res.StatusCode);
        return await res.Content.ReadAsByteArrayAsync(ct);
    }

    /// <summary>Credits used this billing period (character_count), or null if it can't be read.</summary>
    public async Task<long?> CreditsUsedAsync(CancellationToken ct)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, $"{Base}/v1/user/subscription");
            using var doc = await SendJsonAsync(req, "subscription", ct);
            return doc.RootElement.TryGetProperty("character_count", out var c) && c.TryGetInt64(out var n) ? n : null;
        }
        catch (Exception ex) when (ex is ProviderException or HttpRequestException) { return null; }
    }

    private async Task<JsonDocument> SendJsonAsync(HttpRequestMessage req, string what, CancellationToken ct)
    {
        var key = options.Value.ApiKey;
        if (string.IsNullOrWhiteSpace(key)) throw new ProviderException("ELEVENLABS_API_KEY is not set.", 400);
        req.Headers.Add("xi-api-key", key);
        var client = http.CreateClient(HttpClientName);
        HttpResponseMessage res;
        try { res = await client.SendAsync(req, ct); }
        catch (HttpRequestException ex) { throw new ProviderException($"ElevenLabs {what}: {ex.Message}"); }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested) { throw new ProviderException($"ElevenLabs {what}: timed out"); }
        using (res)
        {
            var raw = await res.Content.ReadAsStringAsync(ct);
            if (!res.IsSuccessStatusCode)
            {
                var message = raw;
                try
                {
                    using var err = JsonDocument.Parse(raw);
                    if (err.RootElement.TryGetProperty("detail", out var d))
                        message = d.ValueKind == JsonValueKind.Object && d.TryGetProperty("message", out var m) ? m.GetString() ?? raw : d.ToString();
                }
                catch (JsonException) { }
                throw new ProviderException($"ElevenLabs {what}: HTTP {(int)res.StatusCode} {Short(message, 300)}", (int)res.StatusCode);
            }
            try { return JsonDocument.Parse(raw); }
            catch (JsonException) { throw new ProviderException($"ElevenLabs {what}: the answer was not JSON."); }
        }
    }

    private static string Short(string s, int max) => s.Length <= max ? s : s[..max] + "…";
}
