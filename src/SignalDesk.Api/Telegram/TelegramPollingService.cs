using Microsoft.Extensions.Options;
using SignalDesk.Infrastructure.Integrations;
using SignalDesk.Infrastructure.Telegram;

namespace SignalDesk.Api.Telegram;

/// <summary>
/// Locally Telegram can't reach the API, so the API asks Telegram for button taps (long polling, 25 s at a time).
/// Runs only when TELEGRAM_UPDATES_MODE is "polling" (the default) and the bot token and owner chat id are set.
/// Once deployed (Day 10) the mode becomes "webhook" and this service stays idle.
/// </summary>
public sealed class TelegramPollingService(IServiceScopeFactory scopes, IOptionsMonitor<TelegramOptions> options,
    ILogger<TelegramPollingService> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        var o = options.CurrentValue;
        if (!string.Equals(o.UpdatesMode, "polling", StringComparison.OrdinalIgnoreCase)
            || string.IsNullOrWhiteSpace(o.BotToken) || string.IsNullOrWhiteSpace(o.OwnerChatId))
        {
            log.LogInformation("Telegram polling is off (mode {Mode}, token {Token})", o.UpdatesMode,
                string.IsNullOrWhiteSpace(o.BotToken) ? "missing" : "set");
            return;
        }

        await Task.Yield();
        long offset = 0;
        var webhookCleared = false;
        log.LogInformation("Telegram polling started");
        while (!stop.IsCancellationRequested)
        {
            try
            {
                using var scope = scopes.CreateScope();
                var telegram = scope.ServiceProvider.GetRequiredService<TelegramClient>();
                if (!webhookCleared)
                {
                    await telegram.DeleteWebhookAsync(stop);
                    webhookCleared = true;
                }
                var updates = await telegram.GetUpdatesAsync(offset, 25, stop);
                foreach (var update in updates)
                {
                    if (update.TryGetProperty("update_id", out var idEl) && idEl.TryGetInt64(out var id)) offset = Math.Max(offset, id + 1);
                    using var work = scopes.CreateScope();
                    try
                    {
                        await work.ServiceProvider.GetRequiredService<TelegramUpdateHandler>().HandleAsync(update, stop);
                    }
                    catch (Exception ex) when (!stop.IsCancellationRequested)
                    {
                        log.LogError(ex, "Telegram update {UpdateId} failed", offset - 1);
                    }
                }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                log.LogWarning("Telegram polling error: {Message}. Retrying in 15 s.", ex.Message);
                try { await Task.Delay(TimeSpan.FromSeconds(15), stop); } catch (OperationCanceledException) { break; }
            }
        }
    }
}
