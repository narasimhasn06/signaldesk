using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SignalDesk.Infrastructure.Echo;
using SignalDesk.Infrastructure.Integrations;
using SignalDesk.Infrastructure.Radar;

namespace SignalDesk.Infrastructure.Ai;

/// <summary>Who is asking: the small everyday model reads and sorts, a stronger one writes, the strongest one edits.</summary>
public enum GeminiRole { Everyday, Writer, Editor }

public sealed record GeminiReply(string Text, string Model);

/// <summary>Plain Gemini calls without search: JSON answers (topic judge, card writer) and text embeddings.</summary>
public sealed class GeminiClient(IHttpClientFactory http, IOptions<AiOptions> ai, ILogger<GeminiClient> log)
{
    private const string Base = "https://generativelanguage.googleapis.com/v1beta/models/";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public bool IsConfigured => !string.IsNullOrWhiteSpace(ai.Value.Gemini.ApiKey);
    public string Model => ai.Value.Gemini.Model;
    public string EmbeddingModel => ai.Value.Gemini.EmbeddingModel;

    /// <summary>Asks for a JSON answer (responseMimeType application/json) and returns its text.</summary>
    public async Task<string> GenerateJsonAsync(string prompt, CancellationToken ct) => (await AskAsync(prompt, GeminiRole.Everyday, ct)).Text;

    /// <summary>
    /// The same with the model for the job, and which model answered. When a stronger model isn't available (not on this key, retired, too busy)
    /// the writer falls back to the everyday model; the editor falls back to the writer's model at most, because a weak editor is no editor.
    /// </summary>
    public async Task<GeminiReply> AskAsync(string prompt, GeminiRole role, CancellationToken ct)
    {
        var g = ai.Value.Gemini;
        var writer = string.IsNullOrWhiteSpace(g.WriterModel) ? g.Model : g.WriterModel;
        var editor = string.IsNullOrWhiteSpace(g.EditorModel) ? writer : g.EditorModel;
        string[] models = role switch { GeminiRole.Editor => [editor, writer], GeminiRole.Writer => [writer, g.Model], _ => [g.Model] };
        models = [.. models.Distinct(StringComparer.OrdinalIgnoreCase)];
        for (var i = 0; ; i++)
        {
            try { return new(await JsonAsync(prompt, models[i], role, ct), models[i]); }
            catch (HttpRequestException ex) when (i < models.Length - 1 && (int?)ex.StatusCode is 400 or 403 or 404 or 429 or >= 500)
            {
                log.LogWarning("{Model} is not available for {Role}, using {Next}: {Message}", models[i], role, models[i + 1], ex.Message);
            }
        }
    }

    private async Task<string> JsonAsync(string prompt, string model, GeminiRole role, CancellationToken ct)
    {
        // Gemini 4 thinks before it answers and ignores a temperature; the older small model takes one.
        object config = model.StartsWith("gemini-4", StringComparison.OrdinalIgnoreCase)
            ? new { responseMimeType = "application/json", thinkingConfig = new { thinkingLevel = role == GeminiRole.Editor ? "HIGH" : "MEDIUM" } }
            : new { responseMimeType = "application/json", temperature = 0.4 };
        var body = new { contents = new[] { new { parts = new[] { new { text = prompt } } } }, generationConfig = config };
        using var doc = await PostAsync($"{Uri.EscapeDataString(model)}:generateContent", body, ct, (i, o) => ai.Value.Gemini.ExtraUsd(model, i, o));
        var text = new System.Text.StringBuilder();
        if (doc.RootElement.TryGetProperty("candidates", out var c) && c.ValueKind == JsonValueKind.Array && c.GetArrayLength() > 0
            && c[0].TryGetProperty("content", out var content) && content.TryGetProperty("parts", out var parts))
            foreach (var p in parts.EnumerateArray())
                if (!(p.TryGetProperty("thought", out var th) && th.ValueKind == JsonValueKind.True) && p.TryGetProperty("text", out var t)) text.Append(t.GetString());
        return text.ToString();
    }

    /// <summary>
    /// Asks with Google Search switched on and returns the pages Google really found, in its order. Addresses the model types
    /// itself are often wrong, so they are not used.
    /// </summary>
    public async Task<IReadOnlyList<string>> SearchLinksAsync(string prompt, CancellationToken ct)
    {
        var body = new
        {
            contents = new[] { new { parts = new[] { new { text = prompt } } } },
            tools = new[] { new { google_search = new { } } },
        };
        using var doc = await PostAsync($"{Uri.EscapeDataString(Model)}:generateContent", body, ct);
        var uris = GroundedSearchCollector.ReadAnswer(doc.RootElement.GetRawText()).GroundingUris;
        var resolved = await GroundedSearchCollector.ResolveAsync(http, uris, ct);
        return uris.Where(resolved.ContainsKey).Select(u => resolved[u]).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>One embedding per text (batches of 100), in the same order.</summary>
    public async Task<List<float[]>> EmbedAsync(IReadOnlyList<string> texts, CancellationToken ct)
    {
        var model = EmbeddingModel;
        var result = new List<float[]>(texts.Count);
        for (var start = 0; start < texts.Count; start += 100)
        {
            var batch = texts.Skip(start).Take(100).ToList();
            var body = new
            {
                requests = batch.Select(t => new { model = $"models/{model}", content = new { parts = new[] { new { text = t } } } }).ToArray(),
            };
            using var doc = await PostAsync($"{Uri.EscapeDataString(model)}:batchEmbedContents", body, ct);
            if (!doc.RootElement.TryGetProperty("embeddings", out var embeddings) || embeddings.GetArrayLength() != batch.Count)
                throw new InvalidOperationException($"Gemini {model} returned no embeddings for {batch.Count} texts.");
            foreach (var e in embeddings.EnumerateArray())
            {
                var values = e.GetProperty("values");
                var v = new float[values.GetArrayLength()];
                var i = 0;
                foreach (var x in values.EnumerateArray()) v[i++] = x.GetSingle();
                result.Add(v);
            }
        }
        return result;
    }

    private async Task<JsonDocument> PostAsync(string path, object body, CancellationToken ct, Func<long, long, decimal>? extraUsd = null)
    {
        var key = ai.Value.Gemini.ApiKey;
        if (string.IsNullOrWhiteSpace(key)) throw new InvalidOperationException("GEMINI_API_KEY is not set");
        var client = http.CreateClient(RadarOptions.GeminiClient);
        using var req = new HttpRequestMessage(HttpMethod.Post, Base + path) { Content = JsonContent.Create(body, options: Json) };
        req.Headers.Add("x-goog-api-key", key);
        using var res = await client.SendAsync(req, ct);
        var raw = await res.Content.ReadAsStringAsync(ct);
        if (!res.IsSuccessStatusCode)
        {
            var message = raw;
            try
            {
                using var err = JsonDocument.Parse(raw);
                if (err.RootElement.TryGetProperty("error", out var e) && e.TryGetProperty("message", out var m)) message = m.GetString() ?? raw;
            }
            catch (JsonException) { }
            throw new HttpRequestException($"Gemini HTTP {(int)res.StatusCode}: {(message.Length > 200 ? message[..200] : message)}", null, res.StatusCode);
        }
        var doc = JsonDocument.Parse(raw);
        WorkMeter.Gemini(doc.RootElement, body.GetType().GetProperty("tools") is not null, extraUsd);
        return doc;
    }

    /// <summary>The JSON array or object inside an answer, ignoring code fences and text around it.</summary>
    public static JsonDocument? ParseJson(string answer)
    {
        var start = answer.IndexOfAny(['[', '{']);
        if (start < 0) return null;
        var close = answer[start] == '[' ? ']' : '}';
        var end = answer.LastIndexOf(close);
        if (end <= start) return null;
        try { return JsonDocument.Parse(answer[start..(end + 1)]); }
        catch (JsonException) { return null; }
    }
}
