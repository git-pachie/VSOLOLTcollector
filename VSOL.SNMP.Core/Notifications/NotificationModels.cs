namespace VSOL.SNMP.Core.Notifications;

/// <summary>One queued alert event (dbo.SnmpNotifications) with the ONU's identity and current reading, if any.</summary>
public sealed record PendingNotification(
    long Id,
    string EventType,
    string AlertType,
    string Severity,
    string Message,
    DateTime OccurredAtUtc,
    int Attempts,
    int? PonIndex = null,
    int? OnuIndex = null,
    string? SerialNumber = null,
    string? OnuName = null,
    string? OnuStatus = null,
    decimal? RxPowerDbm = null,
    decimal? TxPowerDbm = null)
{
    public const string Raised = "Raised";
    public const string Cleared = "Cleared";

    public bool IsRaised => string.Equals(EventType, Raised, StringComparison.OrdinalIgnoreCase);
    public bool IsOnu => PonIndex is not null && OnuIndex is not null;
}

public enum NotificationOutcome { Sent, Retry, Skipped, Expired }

public sealed record EmailMessage(string Subject, string TextBody, string HtmlBody);

/// <summary>Notification outbox in the database.</summary>
public interface INotificationRepository
{
    /// <summary>Pending rows for the OLT, oldest first. Failed rows return only if last tried at or before <paramref name="retryBeforeUtc"/>.</summary>
    Task<IReadOnlyList<PendingNotification>> GetPendingAsync(int oltId, DateTime retryBeforeUtc, int maxRows, CancellationToken cancellationToken);
    Task UpdateAsync(int oltId, IReadOnlyCollection<long> ids, NotificationOutcome outcome, DateTime attemptAtUtc, string? error, CancellationToken cancellationToken);
}

public interface IEmailSender
{
    Task SendAsync(EmailMessage message, IReadOnlyList<string> recipients, CancellationToken cancellationToken);
}
