using System.Net;
using System.Net.Mail;
using RetroVideoPortal.Core;

namespace RetroVideoPortal.Infrastructure.Email;

public sealed class SmtpPortalMailSender : IPortalMailSender
{
    private readonly string _host;
    private readonly int _port;
    private readonly string _from;
    private readonly string _baseUrl;

    public SmtpPortalMailSender(IConfiguration configuration)
    {
        _host = configuration["Mail:Host"] ?? "localhost";
        _port = configuration.GetValue("Mail:Port", 1025);
        _from = configuration["Mail:From"] ?? "retroVideoPortal <portal@localhost.test>";
        _baseUrl = (configuration["Portal:BaseUrl"] ?? "http://localhost:8080").TrimEnd('/');
        if (_host is not ("localhost" or "127.0.0.1" or "mailpit"))
            throw new InvalidOperationException("Externe SMTP-Ziele sind in dieser lokalen Version gesperrt.");
    }

    public Task SendShareLinkAsync(string recipient, string title, string message, string link, CancellationToken ct = default) =>
        SendAsync(recipient, "Video-Freigabe: " + title,
            $"<p>Eine Video-Freigabe wurde für Sie erstellt.</p><p><strong>{WebUtility.HtmlEncode(title)}</strong></p><p>{WebUtility.HtmlEncode(message)}</p><p><a href=\"{WebUtility.HtmlEncode(link)}\">Freigabe öffnen</a></p><p>Dieser Link ist persönlich. Der Einmalcode wird separat zugestellt.</p>", ct);

    public Task SendAccessCodeAsync(string recipient, string title, string code, CancellationToken ct = default) =>
        SendAsync(recipient, "Einmalcode für: " + title,
            $"<p>Ihr Einmalcode für <strong>{WebUtility.HtmlEncode(title)}</strong> lautet:</p><p style=\"font-size:24px;font-weight:bold\">{WebUtility.HtmlEncode(code)}</p><p>Der Code ist zehn Minuten gültig und kann nur einmal verwendet werden.</p>", ct);

    private async Task SendAsync(string recipient, string subject, string html, CancellationToken ct)
    {
        var domain = recipient.Split('@').LastOrDefault() ?? "";
        if (!domain.EndsWith(".test", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Für die lokale Anwendung sind ausschließlich Empfänger unter .test erlaubt.");
        using var message = new MailMessage(_from, recipient, subject, html) { IsBodyHtml = true };
        using var client = new SmtpClient(_host, _port) { EnableSsl = false, DeliveryMethod = SmtpDeliveryMethod.Network };
        await client.SendMailAsync(message, ct);
    }
}
