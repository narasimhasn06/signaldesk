using System.Text.Json;
using SignalDesk.Core.Media;
using SignalDesk.Infrastructure.Ai;

namespace SignalDesk.Infrastructure.Media;

/// <summary>
/// Day 7: translates a Short's three parts for workspaces whose Shorts are in Hindi or Kannada (Kodu Labs), with one
/// Gemini JSON call. Names of products, companies and models stay in Latin letters; paragraphs are kept.
/// </summary>
public sealed class ScriptTranslator(GeminiClient gemini)
{
    public static readonly IReadOnlyDictionary<string, string> Languages = new Dictionary<string, string>
    {
        ["en"] = "English", ["hi"] = "Hindi", ["kn"] = "Kannada",
    };

    public bool IsConfigured => gemini.IsConfigured;

    public async Task<ScriptParts> TranslateAsync(ScriptParts parts, string language, CancellationToken ct)
    {
        var name = Languages.TryGetValue(language, out var n) ? n : throw new ProviderException($"Unknown Short language '{language}'.", 400);
        var input = JsonSerializer.Serialize(new { hook = parts.Hook, body = parts.Body, close = parts.Close });
        var prompt = $$"""
            Translate this YouTube Short script from English into natural, spoken {{name}} for a small-business audience in India.
            Rules: keep the meaning and every fact exactly; do not add or drop claims; keep names of companies, products and
            AI models (and their version numbers) in Latin letters as written; keep the body's paragraphs separated by a blank
            line ("\n\n"); keep it about as long as the English.
            Answer with JSON only: {"hook": "...", "body": "...", "close": "..."}

            Script:
            {{input}}
            """;
        for (var attempt = 1; attempt <= 2; attempt++)
        {
            var answer = await gemini.GenerateJsonAsync(prompt, ct);
            using var doc = GeminiClient.ParseJson(answer);
            if (doc is null) continue;
            var r = doc.RootElement;
            string Get(string key) => r.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()!.Trim() : "";
            var t = new ScriptParts(Get("hook"), Get("body"), Get("close"));
            if (t.Hook.Length > 0 && (parts.Close.Length == 0 || t.Close.Length > 0) && (parts.Body.Length == 0 || t.Body.Length > 0)) return t;
        }
        throw new ProviderException($"Gemini did not return a usable {name} translation of the script.");
    }
}
