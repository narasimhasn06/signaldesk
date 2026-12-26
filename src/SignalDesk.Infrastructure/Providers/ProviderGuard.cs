using System.Diagnostics;
using System.Net;
using Microsoft.Extensions.Options;
using SignalDesk.Core.Domain;

namespace SignalDesk.Infrastructure.Providers;

/// <summary>
/// Day 12: around every call to an outside service. Tries again after a short, random wait, but only where a second try can't do
/// anything twice; stops calling a service that keeps failing; and notes each call for the activity page.
/// </summary>
public sealed class ProviderGuard(string provider, ProviderMonitor monitor, IOptions<ProviderOptions> options, TimeProvider clock) : DelegatingHandler
{
    public const int MaxAttempts = 3;
    private static readonly TimeSpan LongestWait = TimeSpan.FromSeconds(15);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        if (monitor.Blocked(provider) is { } until)
            throw new HttpRequestException($"{provider} has not been answering, so SignalDesk waits until {until:HH:mm:ss} UTC before it tries again. Nothing was sent.", null, HttpStatusCode.ServiceUnavailable);

        var watch = Stopwatch.StartNew();
        for (var attempt = 1; ; attempt++)
        {
            HttpResponseMessage? response = null;
            Exception? error = null;
            try { response = await base.SendAsync(request, ct); }
            catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException) { error = ex; }

            var status = (int?)response?.StatusCode;
            var failed = response is null || status is 429 or >= 500;
            if (failed && attempt < MaxAttempts && !ct.IsCancellationRequested && MayRepeat(request, status))
            {
                var wait = Wait(attempt, response);
                if (wait <= LongestWait)
                {
                    response?.Dispose();
                    try { await Task.Delay(wait, ct); }
                    catch (OperationCanceledException) { Note(attempt, status, true, "cancelled while waiting to try again"); throw; }
                    continue;
                }
            }
            Note(attempt, status, failed, error switch
            {
                null => status >= 400 ? $"HTTP {status} {response!.ReasonPhrase}".Trim() : null,
                OperationCanceledException => $"no answer after {watch.Elapsed.TotalSeconds:0} s",
                _ => Cut(provider == Providers.Telegram ? "connection failed" : error.Message),
            });
            if (error is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
            return response!;
        }

        void Note(int attempts, int? status, bool failed, string? problem) => monitor.Record(new ProviderCall
        {
            At = clock.GetUtcNow().UtcDateTime, Provider = provider, Method = request.Method.Method, Target = Target(provider, request.RequestUri), Status = status,
            Milliseconds = (int)Math.Min(int.MaxValue, watch.ElapsedMilliseconds), Attempts = attempts, Error = problem, RequestId = CallScope.RequestId,
        }, failed, status is 401 or 403);
    }

    /// <summary>
    /// Reading is always safe to repeat, and so are Gemini's answers and storing the same file again. A post, an upload or a paid voice is
    /// not: the service may have taken the first one although its answer got lost. Telegram's 429 says that nothing was sent.
    /// </summary>
    public bool MayRepeat(HttpRequestMessage request, int? status) =>
        request.Method == HttpMethod.Get || request.Method == HttpMethod.Head
        || provider == Providers.Gemini
        || (provider == Providers.R2 && request.Method == HttpMethod.Put)
        || (provider == Providers.Telegram && status == 429);

    private TimeSpan Wait(int attempt, HttpResponseMessage? response)
    {
        var after = response?.Headers.RetryAfter;
        if (after?.Delta is { } d) return d;
        if (after?.Date is { } at) return at > clock.GetUtcNow() ? at - clock.GetUtcNow() : TimeSpan.Zero;
        return TimeSpan.FromMilliseconds(options.Value.RetryBaseMs * Math.Pow(2, attempt - 1) * (0.5 + Random.Shared.NextDouble()));
    }

    /// <summary>Host and path only: queries can hold tokens, and Telegram's path always does.</summary>
    public static string Target(string provider, Uri? uri) => uri is null ? ""
        : provider == Providers.Telegram ? uri.AbsolutePath[(uri.AbsolutePath.LastIndexOf('/') + 1)..]
        : Cut(uri.Host + uri.AbsolutePath);

    private static string Cut(string s) => s.Length <= 200 ? s : s[..200];
}
