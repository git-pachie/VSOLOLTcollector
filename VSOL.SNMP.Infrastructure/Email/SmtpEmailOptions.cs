using System.Net.Mail;

namespace VSOL.SNMP.Infrastructure.Email;

/// <summary>SMTP server settings ("SmtpEmail" section). Keep Username and Password out of git (appsettings.Production.json or user-secrets).</summary>
public sealed class SmtpEmailOptions
{
    public const string Section = "SmtpEmail";

    public string Host { get; set; } = "";
    public int Port { get; set; } = 587;
    /// <summary>Empty means the server accepts mail without login (internal relay).</summary>
    public string Username { get; set; } = "";
    public string Password { get; set; } = "";
    /// <summary>STARTTLS. System.Net.Mail does not support implicit TLS (port 465).</summary>
    public bool EnableSsl { get; set; } = true;
    /// <summary>Log in as the Windows account running the service (Exchange/Windows auth) instead of Username/Password.</summary>
    public bool UseDefaultCredentials { get; set; }
    public string FromEmail { get; set; } = "";
    public string FromName { get; set; } = "";
    public int TimeoutSeconds { get; set; } = 30;

    /// <summary>Messages never include the password.</summary>
    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(Host)) errors.Add("SmtpEmail:Host is required.");
        if (Port is < 1 or > 65535) errors.Add("SmtpEmail:Port must be 1-65535.");
        if (Port == 465) errors.Add("SmtpEmail:Port 465 (implicit TLS) is not supported; use 587 with EnableSsl true.");
        if (!MailAddress.TryCreate(FromEmail, out _)) errors.Add("SmtpEmail:FromEmail must be a valid e-mail address.");
        if (FromName.Length > 100) errors.Add("SmtpEmail:FromName must be at most 100 characters.");
        if (!UseDefaultCredentials && Username.Length > 0 && Password.Length == 0) errors.Add("SmtpEmail:Password is required when Username is set.");
        if (TimeoutSeconds is < 5 or > 300) errors.Add("SmtpEmail:TimeoutSeconds must be 5-300.");
        return errors;
    }
}
