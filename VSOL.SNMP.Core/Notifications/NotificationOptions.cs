using System.Net.Mail;
using VSOL.SNMP.Core.Alerts;

namespace VSOL.SNMP.Core.Notifications;

/// <summary>E-mail notifications for alert events. SMTP settings are in the "SmtpEmail" section.</summary>
public sealed class NotificationOptions
{
    public const string Section = "Notifications";

    public static readonly IReadOnlyList<string> AllAlertTypes =
        [AlertEvaluator.OltUnreachable, AlertEvaluator.OnuOffline, AlertEvaluator.LowRxPower, AlertEvaluator.HighRxPower];

    public bool Enabled { get; set; }
    public List<string> Recipients { get; set; } = [];
    public string SubjectPrefix { get; set; } = "[VSOL OLT]";
    /// <summary>How often the outbox is checked. Events from one poll arrive together, so one e-mail per poll at most.</summary>
    public int CheckIntervalSeconds { get; set; } = 60;
    /// <summary>Wait before retrying after an SMTP failure.</summary>
    public int RetryMinutes { get; set; } = 5;
    /// <summary>Events older than this are not sent (Status Expired), for example after a long SMTP outage.</summary>
    public int MaxAgeHours { get; set; } = 24;
    public int MaxPerEmail { get; set; } = 100;
    /// <summary>
    /// Alert types to e-mail. Null or empty means all. (Null default, because the configuration binder appends
    /// to a pre-filled list instead of replacing it.)
    /// </summary>
    public List<string>? AlertTypes { get; set; }

    public IReadOnlyCollection<string> EffectiveAlertTypes =>
        AlertTypes is { Count: > 0 } types ? types : AllAlertTypes;

    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();
        if (Recipients.Count == 0) errors.Add("Notifications:Recipients needs at least one e-mail address.");
        foreach (var recipient in Recipients)
            if (!MailAddress.TryCreate(recipient, out _)) errors.Add($"Notifications:Recipients contains an invalid address: \"{recipient}\".");
        if (SubjectPrefix.Length > 50) errors.Add("Notifications:SubjectPrefix must be at most 50 characters.");
        if (CheckIntervalSeconds is < 10 or > 3600) errors.Add("Notifications:CheckIntervalSeconds must be 10-3600.");
        if (RetryMinutes is < 1 or > 1440) errors.Add("Notifications:RetryMinutes must be 1-1440.");
        if (MaxAgeHours is < 1 or > 720) errors.Add("Notifications:MaxAgeHours must be 1-720.");
        if (MaxPerEmail is < 1 or > 1000) errors.Add("Notifications:MaxPerEmail must be 1-1000.");
        foreach (var type in AlertTypes ?? [])
            if (!AllAlertTypes.Contains(type, StringComparer.OrdinalIgnoreCase))
                errors.Add($"Notifications:AlertTypes contains unknown type \"{type}\". Known: {string.Join(", ", AllAlertTypes)}.");
        return errors;
    }
}
