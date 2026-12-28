using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SignalDesk.Core.Content;
using SignalDesk.Core.Domain;
using SignalDesk.Core.Trust;
using SignalDesk.Infrastructure.Ai;
using SignalDesk.Infrastructure.Content;
using SignalDesk.Infrastructure.Integrations;
using SignalDesk.Infrastructure.Radar;
using SignalDesk.Infrastructure.Research;

namespace SignalDesk.Tests.Quality;

/// <summary>Runs only when scripts\quality-check.ps1 sets the key: it calls the real Gemini and costs a few cents.</summary>
public sealed class LiveFactAttribute : FactAttribute
{
    public LiveFactAttribute()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("QUALITY_GEMINI_KEY"))) Skip = "Needs a Gemini key: run scripts\\quality-check.ps1";
    }
}

/// <summary>Day 13: does the real writer write well, and does the real editor stop what went wrong before without stopping good drafts?</summary>
public class QualityCheck
{
    private static readonly DateTime Now = new(2026, 12, 28, 12, 0, 0, DateTimeKind.Utc);

    private static GeminiClient Gemini()
    {
        string Env(string name, string fallback) => Environment.GetEnvironmentVariable(name) is { Length: > 0 } v ? v : fallback;
        var defaults = new GeminiOptions();
        var options = Options.Create(new AiOptions { Gemini = new GeminiOptions
        {
            ApiKey = Env("QUALITY_GEMINI_KEY", ""), Model = Env("QUALITY_MODEL", defaults.Model),
            WriterModel = Env("QUALITY_WRITER_MODEL", defaults.WriterModel), EditorModel = Env("QUALITY_EDITOR_MODEL", defaults.EditorModel),
        } });
        var client = new ServiceCollection().AddHttpClient(RadarOptions.GeminiClient, c => c.Timeout = TimeSpan.FromSeconds(180));
        if (options.Value.Gemini.ApiKey == "fake") client.ConfigurePrimaryHttpMessageHandler(() => new FakeGemini());   // tries out the check itself, without a key
        var http = client.Services.BuildServiceProvider().GetRequiredService<IHttpClientFactory>();
        return new GeminiClient(http, options, NullLogger<GeminiClient>.Instance);
    }

    private static Draft Post(string body) => new() { PackId = Guid.NewGuid(), Channel = ContentChannel.LinkedIn, Version = 1, IsCurrent = true, Body = body, CreatedBy = "test" };

    [LiveFact]
    [Trait("Category", "Live")]
    public async Task Real_models_on_real_mistakes()
    {
        var gemini = Gemini();
        var editor = new FinalEditor(gemini, NullLogger<FinalEditor>.Instance);
        var checker = new FactChecker(gemini, NullLogger<FactChecker>.Instance);
        var report = new StringBuilder($"SignalDesk quality check, {DateTime.Now:d MMM yyyy HH:mm}\n");
        var models = new[] { GeminiRole.Everyday, GeminiRole.Writer, GeminiRole.Editor }.Select(async r => $"{r}: {(await gemini.AskAsync("Reply with the JSON object {\"ok\":true}", r, CancellationToken.None)).Model}");
        report.AppendLine(string.Join(", ", await Task.WhenAll(models))).AppendLine();

        var results = new (bool Right, bool OldRight, string Text)[QualityCases.All.Length];
        await Parallel.ForAsync(0, results.Length, new ParallelOptions { MaxDegreeOfParallelism = 4 }, async (i, ct) =>
        {
            var c = QualityCases.All[i];
            Draft[] drafts = [Post(c.Draft)];
            var sources = QualityCases.Sources(c.Source);
            var review = await editor.ReviewAsync(drafts[0].PackId, c.Topic, c.MainPoint, drafts, sources, "software developers and founders", Now, ct);
            var old = (await checker.CheckAsync(drafts[0].PackId, drafts, sources, Now, ct)).Claims.Where(x => x.Verdict == ClaimVerdict.Unsupported).ToList();
            // Overlap in either direction: the editor may quote the whole sentence or only its wrong part.
            bool Hits(IEnumerable<ContentClaim> found) => found.Any(f => c.Wrong.Any(w => f.Text.Contains(w, StringComparison.OrdinalIgnoreCase) || w.Contains(f.Text, StringComparison.OrdinalIgnoreCase)));
            var good = c.Wrong.Length == 0;
            var right = review.Ran && (good ? review.Problems.Count == 0 && review.Worth >= FinalEditor.MinWorth : Hits(review.Problems) || review.Worth <= (c.MaxWorth < 5 ? c.MaxWorth : 0));
            var text = new StringBuilder($"{(right ? "OK   " : "WRONG")} {c.Name}  [worth {review.Worth?.ToString(CultureInfo.InvariantCulture) ?? "-"}]\n");
            foreach (var p in review.Problems) text.AppendLine($"        \"{p.Text}\" -> {p.Reason}");
            foreach (var n in review.Notes) text.AppendLine($"        {n}");
            results[i] = (right, good ? old.Count == 0 : Hits(old), text.ToString());
        });
        report.AppendLine($"1. MISTAKES AND GOOD DRAFTS: the new editor got {results.Count(r => r.Right)} of {results.Length} right, the old check alone {results.Count(r => r.OldRight)}.").AppendLine();
        foreach (var r in results) report.Append(r.Text);

        report.AppendLine().AppendLine("2. WRITTEN FROM SCRATCH (write, check, correct up to twice)");
        var written = await Task.WhenAll(QualityCases.ToWrite.Select(t => WriteAsync(gemini, editor, checker, t)));
        foreach (var w in written) report.AppendLine().AppendLine(w.Text);
        report.AppendLine().AppendLine($"SUMMARY: editor {results.Count(r => r.Right)}/{results.Length}, written drafts ready {written.Count(w => w.Ready)}/{written.Length}");

        var path = Environment.GetEnvironmentVariable("QUALITY_REPORT") ?? Path.Combine(Path.GetTempPath(), "quality-report.txt");
        await File.WriteAllTextAsync(path, report.ToString(), new UTF8Encoding(false));
    }

    private static async Task<(bool Ready, string Text)> WriteAsync(GeminiClient gemini, FinalEditor editor, FactChecker checker, (string Topic, string Happened, string Angle, string MainPoint, string Source, string Maker) t)
    {
        var writer = new ContentWriter(gemini, NullLogger<ContentWriter>.Instance);
        var evidence = QualityCases.Sources(t.Source, t.Maker);
        var facts = evidence[0].Summary.Split(". ", StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim().TrimEnd('.'));
        PackSource[] sources = [evidence[0] with { Summary = string.Join(" ", facts.Select(f => $"FACT: {f}.")) }];
        var sheet = new FactSheet([], [], [], [], Now) { MainPoint = t.MainPoint };
        var topic = new Topic { Title = t.Topic, WhatHappened = t.Happened, Angle = t.Angle, FactSheet = JsonSerializer.Serialize(sheet, TopicResearcher.Json) };
        var profile = new BrandProfile { Voice = "a practical builder who explains AI news in plain words", Audience = "software developers and founders", ToneFormal = 30, ToneTechnical = 55 };
        var input = new WriterInput(new Workspace { Slug = "test", Name = "Narasimha SN" }, profile, new ContentSettings(), topic, sources);
        var pack = await writer.WriteAsync(input, CancellationToken.None);
        var id = Guid.NewGuid();
        var drafts = ContentRules.Compose(pack.Pack, ContentRules.RankLinks(sources), LinkPlacement.Body, false).Select(d => ToDraft(d, id)).ToList();
        List<ContentClaim> open = [];
        EditorResult review = new(false, [], null, []);
        var rounds = 0;
        for (; ; rounds++)
        {
            review = await editor.ReviewAsync(id, t.Topic, t.MainPoint, drafts, evidence, profile.Audience, Now, CancellationToken.None);
            var check = await checker.CheckAsync(id, drafts, evidence, Now, CancellationToken.None);
            open = [.. check.Claims.Where(c => c.Verdict == ClaimVerdict.Unsupported), .. review.Problems];
            if (open.Count == 0 || rounds == ContentPackService.FixRounds) break;
            foreach (var g in open.GroupBy(c => c.Channel).ToList())
            {
                var at = drafts.FindIndex(d => d.Channel == g.Key);
                if ((await writer.RewriteAsync(input, g.Key, drafts[at], ContentWriter.FixInstruction(g.ToList()), CancellationToken.None)).Draft is { } better) drafts[at] = ToDraft(better, id);
            }
        }
        var ready = open.Count == 0 && review.Ran && review.Worth >= FinalEditor.MinWorth;
        var sb = new StringBuilder($"=== {t.Topic}\n{(ready ? "READY" : "NOT READY")} after {rounds} correction{(rounds == 1 ? "" : "s")}, by {pack.WrittenBy}\n");
        foreach (var o in open) sb.AppendLine($"  open: [{o.Channel}, {o.CheckedBy}] \"{o.Text}\" -> {o.Reason}");
        foreach (var n in pack.Notes.Concat(review.Notes)) sb.AppendLine($"  {n}");
        foreach (var d in drafts) sb.AppendLine($"--- {d.Channel} ---").AppendLine(FactChecker.TextOf(d));
        return (ready, sb.ToString());
    }

    private static Draft ToDraft(ComposedDraft d, Guid pack) => new()
    {
        PackId = pack, Channel = d.Channel, Version = 1, IsCurrent = true, Title = d.Title, Body = d.Body, Comment = d.Comment, Tags = [.. d.Tags], Lines = [.. d.Lines], CreatedBy = "echo",
    };
}
