using System.Collections.Concurrent;
using Microsoft.Extensions.Options;
using SignalDesk.Core.Domain;

namespace SignalDesk.Infrastructure.Providers;

public sealed class ProviderOptions
{
    public const string Section = "Providers";
    /// <summary>First wait before trying a call again; it doubles, with a random part.</summary>
    public int RetryBaseMs { get; set; } = 600;
    /// <summary>Failed calls in a row before SignalDesk stops calling a service for a while. 0 = never.</summary>
    public int BreakerFailures { get; set; } = 5;
    public int BreakerSeconds { get; set; } = 120;
    /// <summary>Stores the calls and sends the alerts in the background.</summary>
    public bool WatchEnabled { get; set; } = true;
    public int KeepDays { get; set; } = 30;
}

/// <summary>The outside services SignalDesk depends on, with the names people know them by.</summary>
public static class Providers
{
    public const string Gemini = "Gemini", ElevenLabs = "ElevenLabs", R2 = "Cloudflare R2", LinkedIn = "LinkedIn", YouTube = "YouTube",
        Instagram = "Instagram", Telegram = "Telegram", Brevo = "Brevo";
    public static readonly string[] All = [Gemini, ElevenLabs, R2, LinkedIn, YouTube, Instagram, Telegram, Brevo];

    /// <summary>What stops working, for the alert.</summary>
    public static string Effect(string provider) => provider switch
    {
        Gemini => "Topics, drafts and fact checks wait until it is back.",
        ElevenLabs => "New voices and lip sync wait until it is back.",
        R2 => "Finished Shorts can't be stored, so nothing new can go to Instagram.",
        LinkedIn or YouTube or Instagram => $"Posts to {provider} will fail until it is back. Posts that fail are not repeated by themselves: check the Calendar.",
        Brevo => "The weekly report can't be emailed.",
        _ => "",
    };

    /// <summary>
    /// Services that answer 401 or 403 only when the key, the credit or the plan is the problem. The channels aren't here: their
    /// sign-ins have their own check, and Instagram also answers so for a missing optional permission.
    /// </summary>
    public static bool RefusalMeansKey(string provider) => provider is Gemini or ElevenLabs or R2 or Brevo;
}

/// <summary>Set by the web pipeline, so a call can be traced to the click that caused it.</summary>
public static class CallScope
{
    private static readonly AsyncLocal<string?> Id = new();
    public static string? RequestId { get => Id.Value; set => Id.Value = value; }
}

public sealed record ProviderHealth(string Provider, string State, DateTime? LastOkAt, DateTime? LastProblemAt, string? LastProblem, DateTime? PausedUntil);

public enum AlertKind { Down, Back, Refused }
public sealed record ProviderAlert(string Provider, AlertKind Kind, DateTime At, string Detail);

/// <summary>What SignalDesk knows about each service since it started: the circuit breaker, the last problem and what to tell the owner.</summary>
public sealed class ProviderMonitor(IOptions<ProviderOptions> options, TimeProvider clock)
{
    public static readonly TimeSpan RefusedEvery = TimeSpan.FromHours(12);
    private const int MaxQueued = 5_000;

    private sealed class State
    {
        public int Failures;
        public DateTime? OpenUntil, DownSince, LastOkAt, LastProblemAt, RefusedToldAt;
        public bool Trying, DownTold;
        public string? LastProblem;
        public ProviderAlert? Refused;
    }

    private readonly ConcurrentDictionary<string, State> states = new();
    private readonly ConcurrentQueue<ProviderCall> calls = new();
    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    /// <summary>Null = go ahead. Else the time until which the service is left alone; one call is let through after it to test the service.</summary>
    public DateTime? Blocked(string provider)
    {
        var s = states.GetOrAdd(provider, _ => new State());
        lock (s)
        {
            if (s.OpenUntil is not { } until) return null;
            var now = Now;
            if (now < until) return until;
            if (s.Trying) return now.AddSeconds(5);
            s.Trying = true;
            return null;
        }
    }

    public void Record(ProviderCall call, bool failed, bool refused)
    {
        var s = states.GetOrAdd(call.Provider, _ => new State());
        var now = Now;
        lock (s)
        {
            s.Trying = false;
            if (failed || refused) (s.LastProblemAt, s.LastProblem) = (now, call.Error ?? $"HTTP {call.Status}");
            if (failed)
            {
                s.Failures++;
                var o = options.Value;
                // Telegram carries the alerts, so it is never cut off.
                if (o.BreakerFailures > 0 && call.Provider != Providers.Telegram && s.Failures >= o.BreakerFailures)
                {
                    s.OpenUntil = now.AddSeconds(o.BreakerSeconds);
                    s.DownSince ??= now;
                }
            }
            else
            {
                (s.Failures, s.OpenUntil) = (0, null);
                if (!refused) { s.LastOkAt = now; s.RefusedToldAt = null; }
                else if (Providers.RefusalMeansKey(call.Provider) && (s.RefusedToldAt is not { } told || now - told >= RefusedEvery))
                {
                    s.RefusedToldAt = now;
                    s.Refused = new(call.Provider, AlertKind.Refused, now, call.Error ?? $"HTTP {call.Status}");
                }
            }
        }
        calls.Enqueue(call);
        while (calls.Count > MaxQueued) calls.TryDequeue(out _);
    }

    /// <summary>The news since the last time: a service that went down (told once), came back, or refused SignalDesk's key.</summary>
    public List<ProviderAlert> TakeAlerts()
    {
        var list = new List<ProviderAlert>();
        foreach (var (name, s) in states.OrderBy(x => x.Key, StringComparer.Ordinal))
            lock (s)
            {
                if (s.Refused is { } r) { list.Add(r); s.Refused = null; }
                if (s.DownSince is not { } since) continue;
                if (s.OpenUntil is not null)
                {
                    if (s.DownTold) continue;
                    s.DownTold = true;
                    list.Add(new(name, AlertKind.Down, since, s.LastProblem ?? "no answer"));
                }
                else
                {
                    // A hiccup that ended before anyone was told stays in the log.
                    if (s.DownTold) list.Add(new(name, AlertKind.Back, since, ""));
                    (s.DownSince, s.DownTold) = (null, false);
                }
            }
        return list;
    }

    public List<ProviderCall> TakeCalls()
    {
        var list = new List<ProviderCall>();
        while (list.Count < 1_000 && calls.TryDequeue(out var c)) list.Add(c);
        return list;
    }

    public List<ProviderHealth> Health() => Providers.All.Select(p =>
    {
        if (!states.TryGetValue(p, out var s)) return new ProviderHealth(p, "Unused", null, null, null, null);
        lock (s)
        {
            var state = s.OpenUntil is not null ? "Down" : s.LastProblemAt is { } bad && (s.LastOkAt is not { } ok || bad > ok) ? "Problem" : s.LastOkAt is null ? "Unused" : "Working";
            return new ProviderHealth(p, state, s.LastOkAt, s.LastProblemAt, s.LastProblem, s.OpenUntil);
        }
    }).ToList();
}
