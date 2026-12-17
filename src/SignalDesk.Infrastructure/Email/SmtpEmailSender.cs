using System.Net.Mail;
using Microsoft.Extensions.Options;

namespace SignalDesk.Infrastructure.Email;

public sealed class SmtpOptions
{
    public const string Section = "Smtp";
    public string Host { get; set; } = "localhost";
    public int Port { get; set; } = 1028;
    public string From { get; set; } = "Echo <echo@signaldesk.test>";
}

public interface IEmailSender
{
    Task SendAsync(string to, string subject, string textBody, CancellationToken ct = default);
}

/// <summary>Plain SMTP without sign-in: Mailpit locally. Brevo replaces it on Day 11.</summary>
public sealed class SmtpEmailSender(IOptions<SmtpOptions> options) : IEmailSender
{
    public async Task SendAsync(string to, string subject, string textBody, CancellationToken ct = default)
    {
        var o = options.Value;
        using var message = new MailMessage { From = new MailAddress(o.From), Subject = subject, Body = textBody, IsBodyHtml = false };
        message.To.Add(to);
        using var client = new SmtpClient(o.Host, o.Port) { EnableSsl = false, DeliveryMethod = SmtpDeliveryMethod.Network };
        await client.SendMailAsync(message, ct);
    }
}
