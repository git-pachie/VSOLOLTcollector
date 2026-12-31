using System.Net;
using System.Net.Mail;
using System.Net.Mime;
using System.Text;
using VSOL.SNMP.Core.Notifications;

namespace VSOL.SNMP.Infrastructure.Email;

/// <summary>Sends e-mail through SMTP (System.Net.Mail). One message to all recipients, plain text with an HTML alternative.</summary>
public sealed class SmtpEmailSender(SmtpEmailOptions options) : IEmailSender
{
    public async Task SendAsync(EmailMessage message, IReadOnlyList<string> recipients, CancellationToken cancellationToken)
    {
        if (recipients.Count == 0) throw new InvalidOperationException("No recipients.");

        using var client = new SmtpClient(options.Host, options.Port)
        {
            DeliveryMethod = SmtpDeliveryMethod.Network,
            EnableSsl = options.EnableSsl,
            Timeout = options.TimeoutSeconds * 1000,
            // Must be set before Credentials: assigning it resets Credentials.
            UseDefaultCredentials = options.UseDefaultCredentials
        };
        if (!options.UseDefaultCredentials && options.Username.Length > 0)
            client.Credentials = new NetworkCredential(options.Username, options.Password);

        using var mail = new MailMessage
        {
            From = new MailAddress(options.FromEmail, options.FromName),
            Subject = message.Subject,
            SubjectEncoding = Encoding.UTF8,
            Body = message.TextBody,
            BodyEncoding = Encoding.UTF8,
            IsBodyHtml = false
        };
        foreach (var recipient in recipients) mail.To.Add(recipient);
        mail.AlternateViews.Add(AlternateView.CreateAlternateViewFromString(message.HtmlBody, Encoding.UTF8, MediaTypeNames.Text.Html));

        await client.SendMailAsync(mail, cancellationToken);
    }
}
