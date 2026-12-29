using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Options;
using SignalDesk.Infrastructure.Integrations;

namespace SignalDesk.Infrastructure.Telegram;

public sealed record InlineButton(string Text, string CallbackData);

/// <summary>The few Telegram Bot API calls Echo needs. Does nothing when TELEGRAM_BOT_TOKEN or the owner chat id is empty.</summary>
public sealed class TelegramClient(IHttpClientFactory http, IOptions<TelegramOptions> options)
{
    public const string HttpClientName = "telegram";
    private static readonly JsonSerializerOptions Json = new() { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };

    public bool IsConfigured => !string.IsNullOrWhiteSpace(options.Value.BotToken) && !string.IsNullOrWhiteSpace(options.Value.OwnerChatId);
    public string OwnerChatId => options.Value.OwnerChatId.Trim();

    public async Task<long?> SendMessageAsync(string chatId, string html, IReadOnlyList<IReadOnlyList<InlineButton>>? keyboard, CancellationToken ct)
    {
        using var doc = await CallAsync("sendMessage", new
        {
            chat_id = chatId,
            text = html,
            parse_mode = "HTML",
            link_preview_options = new { is_disabled = true },
            reply_markup = Markup(keyboard),
        }, ct);
        return doc.RootElement.GetProperty("result").GetProperty("message_id").GetInt64();
    }

    /// <summary>A video that Telegram fetches from its public address (20 MB at most) and plays in the chat.</summary>
    public async Task SendVideoAsync(string chatId, string url, CancellationToken ct)
    {
        using var _ = await CallAsync("sendVideo", new { chat_id = chatId, video = url, supports_streaming = true }, ct);
    }

    /// <summary>Day 8: a question the owner answers by replying (Telegram opens the reply box by itself).</summary>
    public async Task<long?> SendForceReplyAsync(string chatId, string html, string placeholder, CancellationToken ct)
    {
        using var doc = await CallAsync("sendMessage", new
        {
            chat_id = chatId,
            text = html,
            parse_mode = "HTML",
            reply_markup = new { force_reply = true, input_field_placeholder = placeholder.Length > 64 ? placeholder[..64] : placeholder },
        }, ct);
        return doc.RootElement.GetProperty("result").GetProperty("message_id").GetInt64();
    }

    /// <summary>Day 8: a plain message that also closes the reply box a force-reply question opened (Telegram Desktop keeps it open otherwise).</summary>
    public async Task<long?> SendClosingReplyAsync(string chatId, string html, CancellationToken ct)
    {
        using var doc = await CallAsync("sendMessage", new
        {
            chat_id = chatId,
            text = html,
            parse_mode = "HTML",
            link_preview_options = new { is_disabled = true },
            reply_markup = new { remove_keyboard = true },
        }, ct);
        return doc.RootElement.GetProperty("result").GetProperty("message_id").GetInt64();
    }

    /// <summary>Replaces a sent message's text and buttons (no buttons = the decision is final).</summary>
    public async Task EditMessageAsync(string chatId, long messageId, string html, IReadOnlyList<IReadOnlyList<InlineButton>>? keyboard, CancellationToken ct)
    {
        using var _ = await CallAsync("editMessageText", new
        {
            chat_id = chatId,
            message_id = messageId,
            text = html,
            parse_mode = "HTML",
            link_preview_options = new { is_disabled = true },
            reply_markup = Markup(keyboard) ?? new { inline_keyboard = Array.Empty<object[]>() },
        }, ct);
    }

    /// <summary>The small notice Telegram shows after a button tap.</summary>
    public async Task AnswerCallbackAsync(string callbackId, string text, CancellationToken ct)
    {
        using var _ = await CallAsync("answerCallbackQuery", new { callback_query_id = callbackId, text }, ct);
    }

    /// <summary>Long polling: waits up to timeoutSeconds for new updates after offset.</summary>
    public async Task<List<JsonElement>> GetUpdatesAsync(long offset, int timeoutSeconds, CancellationToken ct)
    {
        using var doc = await CallAsync("getUpdates", new { offset, timeout = timeoutSeconds, allowed_updates = new[] { "message", "callback_query" } }, ct);
        return doc.RootElement.GetProperty("result").EnumerateArray().Select(e => e.Clone()).ToList();
    }

    /// <summary>getUpdates does not work while a webhook is set, so local polling removes it first.</summary>
    public async Task DeleteWebhookAsync(CancellationToken ct)
    {
        using var _ = await CallAsync("deleteWebhook", new { drop_pending_updates = false }, ct);
    }

    private static object? Markup(IReadOnlyList<IReadOnlyList<InlineButton>>? keyboard) => keyboard is null
        ? null
        : new { inline_keyboard = keyboard.Select(row => row.Select(b => new { text = b.Text, callback_data = b.CallbackData }).ToArray()).ToArray() };

    private async Task<JsonDocument> CallAsync(string method, object body, CancellationToken ct)
    {
        var o = options.Value;
        if (string.IsNullOrWhiteSpace(o.BotToken)) throw new InvalidOperationException("TELEGRAM_BOT_TOKEN is not set");
        var client = http.CreateClient(HttpClientName);
        using var res = await client.PostAsJsonAsync($"{o.ApiBaseUrl.TrimEnd('/')}/bot{o.BotToken}/{method}", body, Json, ct);
        var raw = await res.Content.ReadAsStringAsync(ct);
        JsonDocument doc;
        try { doc = JsonDocument.Parse(raw); }
        catch (JsonException) { throw new HttpRequestException($"Telegram {method}: HTTP {(int)res.StatusCode}", null, res.StatusCode); }
        if (doc.RootElement.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.True) return doc;
        var description = doc.RootElement.TryGetProperty("description", out var d) ? d.GetString() : null;
        doc.Dispose();
        // The token is part of the URL: never put the URL in an error message.
        throw new HttpRequestException($"Telegram {method} failed: {description ?? $"HTTP {(int)res.StatusCode}"}", null, res.StatusCode);
    }
}
