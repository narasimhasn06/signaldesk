using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using SignalDesk.Core.Content;
using SignalDesk.Core.Domain;
using SignalDesk.Core.Media;
using SignalDesk.Infrastructure.Ai;

namespace SignalDesk.Infrastructure.Content;

public sealed class ContentOptions
{
    public const string Section = "Content";
    /// <summary>Picking a topic starts the writer in the background. Tests switch it off and build packs on request.</summary>
    public bool AutoBuildOnPick { get; set; } = true;
    /// <summary>Where the web app runs; Telegram's "Edit on web" and the LinkedIn callback point here.</summary>
    public string WebBaseUrl { get; set; } = "http://localhost:5176";
    /// <summary>Local times for posts approved on the phone, one a day per channel: the LinkedIn post, and the Short on YouTube and Instagram.</summary>
    public string LinkedInAt { get; set; } = "12:00";
    public string ShortAt { get; set; } = "18:00";
    /// <summary>The most news items the writer and checker read for one topic.</summary>
    public int MaxSources { get; set; } = 8;
}

public sealed record WriterInput(Workspace Workspace, BrandProfile? Profile, ContentSettings Settings, Topic Topic, IReadOnlyList<PackSource> Sources);

public sealed record WriterResult(WrittenPack Pack, string WrittenBy, List<string> Notes);

/// <summary>Day 8: one draft rewritten with an instruction; Draft is null when nothing usable came back.</summary>
public sealed record RewriteResult(ComposedDraft? Draft, string WrittenBy, List<string> Notes);

/// <summary>
/// One Gemini call (JSON answer) writes all four drafts from the topic card, its sources and the brand profile.
/// Without a key, or when Gemini fails twice, a template builds plainer drafts from the topic card so the flow still works.
/// </summary>
public sealed class ContentWriter(GeminiClient gemini, ILogger<ContentWriter> log)
{
    public async Task<WriterResult> WriteAsync(WriterInput input, CancellationToken ct)
    {
        var notes = new List<string>();
        if (!gemini.IsConfigured)
        {
            notes.Add("No GEMINI_API_KEY: the drafts come from the topic card (template writer).");
            return new(Template(input), "template", notes);
        }

        List<string> problems = [];
        for (var attempt = 1; attempt <= 2; attempt++)
        {
            try
            {
                var answer = await gemini.AskAsync(Prompt(input, problems), GeminiRole.Writer, ct);
                using var doc = GeminiClient.ParseJson(answer.Text);
                problems = [];
                if (doc is null) { problems.Add("the answer had no JSON"); continue; }
                var pack = ContentRules.Parse(doc.RootElement, problems);
                if (pack is not null)
                {
                    // Day 6: the script becomes a voice-over, so a short one gets one more try.
                    var words = ContentRules.Words(string.Join(" ", new[] { pack.ScriptHook }.Concat(pack.ScriptBeats).Append(pack.ScriptCta)));
                    if (words >= ContentRules.ScriptMinWords || attempt == 2)
                    {
                        if (words < ContentRules.ScriptMinWords) notes.Add($"The Short script is {words} words (aim for 120–150); lengthen it before rendering.");
                        return new(pack, $"gemini:{answer.Model}", notes);
                    }
                    problems.Add($"the script (hook + beats + cta) is only {words} words; it must total 120-150 words, so make each beat 30-40 words");
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException && !ct.IsCancellationRequested)
            {
                log.LogWarning("Gemini writer failed: {Message}", ex.Message);
                notes.Add($"Gemini writer failed ({Short(ex.Message)}); used the template writer.");
                return new(Template(input), "template", notes);
            }
        }
        notes.Add($"Gemini's answer didn't have the pack's shape ({string.Join("; ", problems.Take(3))}); used the template writer.");
        return new(Template(input), "template", notes);
    }

    /// <summary>
    /// Day 9: the words on the Short's thumbnail (label, three-line headline, pill) from the YouTube title and the script,
    /// in the Short's language, with the facts rule (every number must be in the title or script). Without Gemini, or when
    /// two answers don't fit, a plain version is cut from the title.
    /// </summary>
    public async Task<(ThumbnailText Text, string By)> ThumbnailTextAsync(string title, string script, string language, CancellationToken ct)
    {
        var allowed = $"{title}\n{script}";
        if (!gemini.IsConfigured) return (ThumbnailRules.FromTitle(title), "template");
        List<string> problems = [];
        for (var attempt = 1; attempt <= 2; attempt++)
        {
            try
            {
                using var doc = GeminiClient.ParseJson(await gemini.GenerateJsonAsync(ThumbnailPrompt(title, script, language, problems), ct));
                problems = [];
                if (doc is null) { problems.Add("the answer had no JSON"); continue; }
                string S(string name) => doc.RootElement.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
                var text = ThumbnailRules.Clean(new ThumbnailText(S("label"), S("top"), S("highlight"), S("bottom"), S("pill")));
                problems = ThumbnailRules.Problems(text, allowed);
                if (problems.Count == 0) return (text, $"gemini:{gemini.Model}");
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException && !ct.IsCancellationRequested)
            {
                log.LogWarning("Gemini thumbnail text failed: {Message}", ex.Message);
                break;
            }
        }
        return (ThumbnailRules.FromTitle(title), "template");
    }

    public static string ThumbnailPrompt(string title, string script, string language, IReadOnlyList<string> previousProblems)
    {
        var lang = language switch { "hi" => "Hindi (Devanagari script; product and company names stay in English)", "kn" => "Kannada (Kannada script; product and company names stay in English)", _ => "English" };
        var sb = new StringBuilder();
        sb.AppendLine("You write the words on a YouTube Shorts thumbnail for a daily AI-news channel for developers and builders.");
        sb.AppendLine("The format is fixed: a small LABEL in a pill at the top (company · product, e.g. \"OPENAI · GPT-6.3 ASTRA\"),");
        sb.AppendLine("then a three-line HEADLINE read top to bottom as one punchy phrase: TOP line, HIGHLIGHT line (the biggest, most striking");
        sb.AppendLine("words, e.g. \"24 HOURS\" or \"CLAUDE\"), BOTTOM line; then a PILL line saying what the viewer gets (e.g. \"What it means for developers\").");
        sb.AppendLine("Examples: {\"label\":\"PERPLEXITY FOR ENGINEERING\",\"top\":\"GEMINI WRITES.\",\"highlight\":\"CLAUDE\",\"bottom\":\"REVIEWS.\",\"pill\":\"2 rival AIs, 1 coding agent\"}");
        sb.AppendLine("and {\"label\":\"OPENAI · GPT-6.3 ASTRA\",\"top\":\"AI that works\",\"highlight\":\"24 HOURS\",\"bottom\":\"on ONE task\",\"pill\":\"What it means for developers\"}.");
        sb.AppendLine($"Rules: label at most {ThumbnailRules.LabelMax} characters; top and bottom at most {ThumbnailRules.LineMax}; highlight at most {ThumbnailRules.HighlightMax} (uppercase); pill at most {ThumbnailRules.PillMax}.");
        sb.AppendLine("Use only facts in the title and script below: no new numbers, names or claims. No emoji, no hashtags, no clickbait that the video doesn't deliver.");
        sb.AppendLine($"Write the headline and pill in {lang}.");
        if (previousProblems.Count > 0) sb.AppendLine("Your last answer had these problems, fix them: " + string.Join("; ", previousProblems));
        sb.AppendLine("Answer with JSON only: {\"label\":\"\",\"top\":\"\",\"highlight\":\"\",\"bottom\":\"\",\"pill\":\"\"}");
        sb.AppendLine().AppendLine("TITLE: " + title).AppendLine("SCRIPT:").AppendLine(script);
        return sb.ToString();
    }

    /// <summary>
    /// Day 8: rewrites one draft following the owner's instruction ("shorter hook", "more technical"), with the same
    /// facts rule as the writer. Without Gemini the template writer's version of that draft comes back instead.
    /// </summary>
    public async Task<RewriteResult> RewriteAsync(WriterInput input, ContentChannel channel, Draft current, string instruction, CancellationToken ct)
    {
        if (!gemini.IsConfigured)
        {
            var drafts = ContentRules.Compose(Template(input), ContentRules.RankLinks(input.Sources), input.Settings.LinkPlacement, input.Settings.AllowEmoji);
            return new(drafts.FirstOrDefault(d => d.Channel == channel), "template",
                ["No GEMINI_API_KEY: rewritten from the topic card; the instruction was not applied."]);
        }
        List<string> problems = [];
        for (var attempt = 1; attempt <= 2; attempt++)
        {
            try
            {
                var answer = await gemini.AskAsync(RewritePrompt(input, channel, current, instruction, problems), GeminiRole.Writer, ct);
                using var doc = GeminiClient.ParseJson(answer.Text);
                problems = [];
                if (doc is null || doc.RootElement.ValueKind != JsonValueKind.Object) { problems.Add("the answer had no JSON object"); continue; }
                var r = doc.RootElement;
                string Str(string key, string fallback) => r.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? StrayLetters.Remove(v.GetString()!).Trim() : fallback;
                List<string> List(string key, IReadOnlyList<string> fallback) => r.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Array
                    ? v.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!.Trim()).Where(x => x.Length > 0).ToList()
                    : [.. fallback];
                var body = Str("body", "");
                if (body.Length == 0) { problems.Add("body was empty"); continue; }
                if (channel == ContentChannel.LinkedIn && current.Body.Contains("Sources:", StringComparison.Ordinal) && !body.Contains("Sources:", StringComparison.Ordinal))
                {
                    problems.Add("the Sources: block and its links were dropped; keep them exactly");
                    continue;
                }
                return new(new ComposedDraft(channel, Str("title", current.Title), body, Str("comment", current.Comment),
                    List("tags", current.Tags), List("lines", current.Lines)), $"gemini:{answer.Model}", []);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException && !ct.IsCancellationRequested)
            {
                log.LogWarning("Gemini rewrite failed: {Message}", ex.Message);
                return new(null, "gemini", [$"Gemini failed ({Short(ex.Message)}). Try again in a minute."]);
            }
        }
        return new(null, "gemini", [$"Gemini's answer was not usable ({string.Join("; ", problems.Take(3))}). Try again or edit by hand."]);
    }

    /// <summary>What the review found, as an instruction for the rewrite.</summary>
    public static string FixInstruction(IReadOnlyList<ContentClaim> open) =>
        "A strict fact-check refused the lines below. Fix each one: remove it, or reword it so a FACT in the sources fully supports it. "
        + "When a figure is the maker's own, say who reports it. Don't replace a removed line with a new claim, keep the length about the same with advice "
        + "or a question if needed, and leave every other line as it is.\n"
        + string.Join("\n", open.Select(c => $"- \"{c.Text}\": {c.Reason}"));

    public static string RewritePrompt(WriterInput input, ContentChannel channel, Draft current, string instruction, IReadOnlyList<string> previousProblems)
    {
        var sb = new StringBuilder();
        var p = input.Profile;
        sb.AppendLine($"You edit one social media draft for \"{input.Workspace.Name}\", in its own voice.");
        if (p is not null)
        {
            sb.AppendLine($"Voice: {p.Voice}. Audience: {p.Audience}.");
            if (p.BannedWords.Count > 0) sb.AppendLine($"Never use these words: {string.Join(", ", p.BannedWords)}.");
        }
        sb.AppendLine(input.Settings.AllowEmoji ? "A few emoji are fine." : "Do not use any emoji.");
        sb.AppendLine();
        sb.AppendLine("Keep a figure with what it was measured on: when a source gives a number for one test, group, product or period, name that one and never let it read as true for all of them.");
        sb.AppendLine("A plan stays a plan: when a source says someone \"will\" do something, never write that it is done or already in force, and give no advice that relies on it.");
        sb.AppendLine("When a source is unsure (\"reportedly\", \"may\", \"according to one paper\"), stay as unsure and name who reports it.");
        sb.AppendLine("FACTS RULE: use only facts stated in the SOURCES below. Do not add numbers, prices, dates, names, features or");
        sb.AppendLine("quotes that are not in them, even if the instruction asks for them. Opinions and advice are fine.");
        sb.AppendLine(AdviceRules.PromptRule);
        sb.AppendLine();
        sb.AppendLine("SOURCES:");
        foreach (var s in input.Sources) sb.AppendLine($"[{s.Number}] {s.SourceName}: {s.Title}. {s.Summary}");
        sb.AppendLine();
        sb.AppendLine($"INSTRUCTION FROM THE OWNER: {instruction}");
        sb.AppendLine("Change only what the instruction asks for; keep everything else as it is.");
        sb.AppendLine();
        var (what, shape) = channel switch
        {
            ContentChannel.LinkedIn => ("the LinkedIn post. Keep its \"Sources:\" block, its links and its hashtags exactly as they are. Under 3,000 characters.",
                "{\"body\":\"...\"}"),
            ContentChannel.Script => ("the spoken Short script: hook, three beats and a call to action separated by blank lines, 120-150 words in total; "
                + "plus on-screen headlines under 45 characters each: exactly one for every paragraph between the hook and the call to action, in the same order.", "{\"body\":\"...\",\"lines\":[\"...\"]}"),
            ContentChannel.YouTube => ("the YouTube title (under 70 characters), description (keep its source links), 8-12 tags and the pinned comment (under 240 characters, no links).",
                "{\"title\":\"...\",\"body\":\"...\",\"tags\":[\"...\"],\"comment\":\"...\"}"),
            _ => ("the Instagram caption: 2-4 short sentences that name the sources, then its hashtags. Under 2,200 characters; and the pinned comment (under 240 characters, no links).", "{\"body\":\"...\",\"comment\":\"...\"}"),
        };
        sb.AppendLine($"THE DRAFT is {what}");
        if (current.Title.Length > 0) sb.AppendLine($"Title: {current.Title}");
        sb.AppendLine("Text:");
        sb.AppendLine(current.Body);
        if (channel is ContentChannel.YouTube or ContentChannel.Instagram) sb.AppendLine($"Pinned comment: {(current.Comment.Length > 0 ? current.Comment : "(none yet: write one)")}");
        if (current.Lines.Count > 0) sb.AppendLine($"Headlines: {string.Join(" | ", current.Lines)}");
        if (current.Tags.Count > 0) sb.AppendLine($"Tags: {string.Join(", ", current.Tags)}");
        sb.AppendLine();
        sb.AppendLine($"Answer with JSON only, in exactly this shape: {shape}");
        if (previousProblems.Count > 0) sb.AppendLine($"Your last answer had these problems, fix them: {string.Join("; ", previousProblems)}.");
        return sb.ToString();
    }

    public static string Prompt(WriterInput input, IReadOnlyList<string> previousProblems)
    {
        var p = input.Profile;
        var t = input.Topic;
        var sb = new StringBuilder();
        sb.AppendLine($"You write social media posts for \"{input.Workspace.Name}\", in its own voice.");
        if (p is not null)
        {
            sb.AppendLine($"Voice: {p.Voice}");
            sb.AppendLine($"Audience: {p.Audience}");
            sb.AppendLine($"Tone (0-100): formal {p.ToneFormal}, technical {p.ToneTechnical}, opinionated {p.ToneOpinion}.");
            if (p.BannedWords.Count > 0) sb.AppendLine($"Never use these words: {string.Join(", ", p.BannedWords)}.");
        }
        sb.AppendLine(input.Settings.AllowEmoji ? "A few emoji are fine." : "Do not use any emoji.");
        sb.AppendLine();
        sb.AppendLine("Keep a figure with what it was measured on: when a source gives a number for one test, group, product or period, name that one and never let it read as true for all of them.");
        sb.AppendLine("A plan stays a plan: when a source says someone \"will\" do something, never write that it is done or already in force, and give no advice that relies on it.");
        sb.AppendLine("When a source is unsure (\"reportedly\", \"may\", \"according to one paper\"), stay as unsure and name who reports it.");
        sb.AppendLine("FACTS RULE: use only facts stated in the SOURCES below. Do not add numbers, prices, dates, names, features or");
        sb.AppendLine("quotes that are not in them. If a detail is not in the sources, leave it out. Opinions and advice are fine, but advice must not");
        sb.AppendLine("promise a benefit (faster, cheaper, more accurate, lower latency) that no source states. When a source says a figure is the");
        sb.AppendLine("maker's own, each draft that uses it says who reports it, by name (\"Cultured Code says\"). Never tell readers to adopt something new without a caveat.");
        sb.AppendLine();
        sb.AppendLine(AdviceRules.PromptRule);
        sb.AppendLine();
        sb.AppendLine($"TOPIC: {t.Title}");
        if (t.WhatHappened.Length > 0) sb.AppendLine($"What happened: {t.WhatHappened}");
        if (t.WhyItMatters.Length > 0) sb.AppendLine($"Why it matters: {t.WhyItMatters}");
        if (t.Angle.Length > 0) sb.AppendLine($"Suggested angle: {t.Angle}");
        sb.AppendLine("The lines above are notes by an assistant and can be wrong. Where the SOURCES say something else, follow the sources; drop an angle they don't carry.");
        if (ContentPackService.SheetOf(t)?.MainPoint is { } main) sb.AppendLine($"MAIN POINT, proven in the sources: {main} Every draft must leave the reader with exactly this.");
        sb.AppendLine("USEFUL RULE: a reader who gives this 30 seconds must learn what really happened, why it concerns them, and one thing to do or watch for that follows");
        sb.AppendLine("from the facts. If something failed, was stopped or is only planned, that belongs in the first lines.");
        sb.AppendLine();
        sb.AppendLine("SOURCES:");
        foreach (var s in input.Sources)
            sb.AppendLine($"[{s.Number}] {s.SourceName}: {s.Title}. {s.Summary}");
        sb.AppendLine();
        // The first live draft (25 Dec 2026) was correct but read like release notes: these rules are about that.
        sb.AppendLine("""
            STYLE RULE: write the way a practical builder talks to a colleague, not like release notes.
            - Lead with what the reader can now do, or the catch they should know. Not "X released a public beta adding Y".
            - Short sentences, everyday words. Explain a term once in plain words (Model Context Protocol, or MCP: the standard that connects
              AI apps to other tools), then use its short name. No stiff phrases such as "wire LLMs into workflows", "allows connecting",
              "protocol servers" or "adopting this beta".
            - Say each fact once per draft, and keep clear who does what (the AI opens the app, not the reader).
            - Correct grammar and apostrophes ("users' Macs"). Call a company by its name, never "the project".
            - When the sources say what the AI or a company can see, store or change, tell the reader: that is the caveat that matters most.
            - Advice is one concrete step the reader can take today.
            """);
        sb.AppendLine("Write four drafts and answer with JSON only, in exactly this shape:");
        sb.AppendLine("""
            {"linkedin":{"text":"...","hashtags":["...","...","..."]},
             "script":{"hook":"...","beats":["...","...","..."],"cta":"...","headlines":["...","...","..."]},
             "youtube":{"title":"...","description":"...","tags":["..."]},
             "instagram":{"caption":"...","hashtags":["..."]},
             "pinnedComment":"..."}
            """);
        sb.AppendLine("""
            LinkedIn text: plain text, easy to read on a phone. A one-line hook, a blank line, 3 or 4 short points (each on its own line starting with "- ",
            one idea and at most 20 words each; a condition that belongs to a figure stays with it), at most one date in the whole post and only when the reader needs it,
            a blank line, then one question for readers. Under 800 characters. No links and no hashtags in the text (Echo adds the
            source links and the 3 hashtags you list).
            Script: a 45-60 second Short read aloud, 120-150 words in total across hook, beats and cta (each beat 30-40 words,
            count them). The hook is under 10 words
            and makes people stay: a question the viewer has, or a surprising true fact. Three beats: what happened, why it matters, what to do about it. The cta asks people to follow
            for more AI news; no numbers in the cta. Headlines: exactly 3 on-screen lines, one for each beat in the same order, each under 45 characters.
            Each one says what that beat says; none is about the hook or the cta.
            YouTube: title under 70 characters, no clickbait; description 2-3 sentences (Echo adds the source links); 8-12 tags.
            Instagram: caption of 2-4 short sentences that names the sources; 5-8 hashtags.
            Pinned comment: the first comment under the Short and the Reel, under 240 characters. One or two sentences with a true detail
            or limit that the script leaves out (who measured a figure, a condition, an end date), a blank line, then one easy question
            viewers can answer from their own experience. No links, no hashtags, no request to follow or like.
            Hashtags and tags are single words without spaces or the # sign.
            """);
        if (previousProblems.Count > 0)
            sb.AppendLine($"Your last answer had these problems, fix them: {string.Join("; ", previousProblems.Take(5))}.");
        return sb.ToString();
    }

    /// <summary>Plain drafts from the topic card, for when Gemini is not available.</summary>
    public static WrittenPack Template(WriterInput input)
    {
        var t = input.Topic;
        var points = new[] { t.WhatHappened, t.WhyItMatters, t.Angle }.Where(s => !string.IsNullOrWhiteSpace(s)).ToList();
        if (points.Count == 0) points.Add(t.Title);
        var linkedIn = $"{t.Title}\n\n{string.Join("\n", points.Select(x => "- " + x))}\n\nWhat would you build with this?";
        var brandTags = input.Profile?.DefaultHashtags ?? [];
        var hook = string.Join(' ', t.Title.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(9));
        var beats = points.Count >= 3 ? points : [.. points, "Here is what to watch next."];
        var headlines = new[] { t.Title, FirstSentence(t.WhyItMatters), "Sources in the description" }
            .Where(h => h.Length > 0).Select(h => Cut(h, 45)).ToList();
        var caption = $"{t.Title}\n\n{string.Join(" ", points.Take(2))}";
        return new WrittenPack(
            linkedIn, [.. brandTags, "AI", "AINews", "Automation"],
            hook, beats, "Follow for more AI news, explained simply.", headlines,
            Cut(t.Title, ContentRules.YouTubeTitleMax), string.Join(" ", points.Take(2)), ["AI", "AI news", "artificial intelligence", "automation"],
            caption, [.. brandTags, "AI", "AINews", "ArtificialIntelligence", "Tech", "Automation"],
            "Would you use this in your own work? Tell us how, or what stops you.");
    }

    private static string FirstSentence(string s)
    {
        var end = s.IndexOfAny(['.', '!', '?']);
        return (end > 0 ? s[..end] : s).Trim();
    }

    private static string Cut(string s, int max) => s.Length <= max ? s : s[..(max - 1)].TrimEnd() + "…";

    private static string Short(string s) => s.Length > 120 ? s[..120] + "…" : s;
}
