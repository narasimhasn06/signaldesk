using System.Net.Http.Json;
using System.Net.Mail;
using System.Net.Mime;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace SignalDesk.Infrastructure.Email;

public sealed class SmtpOptions
{
    public const string Section = "Smtp";
    public string Host { get; set; } = "localhost";
    public int Port { get; set; } = 1028;
    public string From { get; set; } = "Echo <echo@signaldesk.test>";
}

/// <summary>Day 11: Brevo sends the real emails. Without a key, emails go to the local Mailpit.</summary>
public sealed class BrevoOptions
{
    public const string Section = "Brevo";
    public string ApiKey { get; set; } = "";
    /// <summary>A sender on a domain that is authenticated in Brevo, for example "Echo (SignalDesk) &lt;hello@example.com&gt;".</summary>
    public string From { get; set; } = "";
    public string ApiBaseUrl { get; set; } = "https://api.brevo.com";
}

public interface IEmailSender
{
    /// <summary>False when this server has nowhere to send emails.</summary>
    bool IsReady { get; }
    Task SendAsync(string to, string subject, string textBody, string? htmlBody = null, CancellationToken ct = default);
}

/// <summary>Plain SMTP without sign-in: Mailpit on the laptop.</summary>
public sealed class SmtpEmailSender(IOptions<SmtpOptions> options) : IEmailSender
{
    /// <summary>The default host is the laptop's Mailpit, which a deployed server doesn't have.</summary>
    public bool IsReady => options.Value.Host != "localhost" || Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT") is not (null or "Production");

    public async Task SendAsync(string to, string subject, string textBody, string? htmlBody = null, CancellationToken ct = default)
    {
        var o = options.Value;
        using var message = new MailMessage { From = new MailAddress(o.From), Subject = subject, Body = textBody, IsBodyHtml = false };
        if (htmlBody is not null) message.AlternateViews.Add(AlternateView.CreateAlternateViewFromString(htmlBody, Encoding.UTF8, MediaTypeNames.Text.Html));
        message.To.Add(to);
        using var client = new SmtpClient(o.Host, o.Port) { EnableSsl = false, DeliveryMethod = SmtpDeliveryMethod.Network };
        await client.SendMailAsync(message, ct);
    }
}

/// <summary>Brevo's transactional email API (POST /v3/smtp/email). It takes one body per email: HTML when there is one, else text.</summary>
public sealed class BrevoEmailSender(IHttpClientFactory http, IOptions<BrevoOptions> options) : IEmailSender
{
    public const string HttpClientName = "brevo";
    public bool IsReady => options.Value.ApiKey.Length > 0 && MailAddress.TryCreate(options.Value.From, out _);

    public async Task SendAsync(string to, string subject, string textBody, string? htmlBody = null, CancellationToken ct = default)
    {
        var o = options.Value;
        if (!MailAddress.TryCreate(o.From, out var from)) throw new InvalidOperationException("Set Brevo__From to a sender that is verified in Brevo.");
        var body = new Dictionary<string, object>
        {
            ["sender"] = new { name = from.DisplayName.Length > 0 ? from.DisplayName : "Echo", email = from.Address },
            ["to"] = new[] { new { email = to } },
            ["subject"] = subject,
            [htmlBody is null ? "textContent" : "htmlContent"] = htmlBody ?? textBody,
        };
        using var req = new HttpRequestMessage(HttpMethod.Post, $"{o.ApiBaseUrl.TrimEnd('/')}/v3/smtp/email") { Content = JsonContent.Create(body) };
        req.Headers.Add("api-key", o.ApiKey);
        req.Headers.Accept.ParseAdd("application/json");
        using var res = await http.CreateClient(HttpClientName).SendAsync(req, ct);
        if (res.IsSuccessStatusCode) return;
        var raw = await res.Content.ReadAsStringAsync(ct);
        var message = raw;
        try
        {
            using var d = JsonDocument.Parse(raw);
            if (d.RootElement.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String) message = m.GetString()!;
        }
        catch (JsonException) { }
        throw new HttpRequestException($"Brevo HTTP {(int)res.StatusCode}: {(message.Length > 200 ? message[..200] : message)}", null, res.StatusCode);
    }
}
