using Microsoft.Extensions.Logging;

namespace VSOL.SNMP.Core.Notifications;

/// <summary>
/// Sends this OLT's pending notifications as one e-mail per run.
/// - Older than MaxAgeHours: marked Expired, not sent.
/// - Alert type not in AlertTypes: marked Skipped.
/// - SMTP failure: rows stay Pending and are retried after RetryMinutes.
/// Delivery is at least once: if the database update fails after a successful send, the next run sends again.
/// </summary>
public sealed class NotificationDispatcher(
    ISnmpRepository snmpRepository,
    INotificationRepository repository,
    IEmailSender sender,
    NotificationOptions options,
    string instanceName,
    string managementIp,
    TimeProvider time,
    TimeZoneInfo zone,
    ILogger<NotificationDispatcher> logger)
{
    private int? _oltId;

    public string InstanceName => instanceName;

    /// <summary>Returns the number of notifications e-mailed.</summary>
    public async Task<int> RunOnceAsync(CancellationToken cancellationToken)
    {
        _oltId ??= await snmpRepository.EnsureOltAsync(instanceName, managementIp, cancellationToken);
        var oltId = _oltId.Value;
        var now = time.GetUtcNow().UtcDateTime;

        var pending = await repository.GetPendingAsync(oltId, now.AddMinutes(-options.RetryMinutes), options.MaxPerEmail, cancellationToken);
        if (pending.Count == 0) return 0;

        var cutoff = now.AddHours(-options.MaxAgeHours);
        var expired = pending.Where(p => p.OccurredAtUtc < cutoff).ToList();
        if (expired.Count > 0)
        {
            await repository.UpdateAsync(oltId, Ids(expired), NotificationOutcome.Expired, now, null, cancellationToken);
            logger.LogWarning("{Count} notifications older than {Hours} h were not sent (expired)", expired.Count, options.MaxAgeHours);
        }

        var types = new HashSet<string>(options.EffectiveAlertTypes, StringComparer.OrdinalIgnoreCase);
        var current = pending.Except(expired).ToList();
        var skipped = current.Where(p => !types.Contains(p.AlertType)).ToList();
        if (skipped.Count > 0)
            await repository.UpdateAsync(oltId, Ids(skipped), NotificationOutcome.Skipped, now, null, cancellationToken);

        var toSend = current.Except(skipped).ToList();
        if (toSend.Count == 0) return 0;

        var message = NotificationComposer.Compose(options.SubjectPrefix, instanceName, managementIp, toSend, zone);
        try
        {
            await sender.SendAsync(message, options.Recipients, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            await repository.UpdateAsync(oltId, Ids(toSend), NotificationOutcome.Retry, now, Truncate($"{ex.GetType().Name}: {ex.Message}", 400), cancellationToken);
            logger.LogWarning(ex, "Sending {Count} notifications failed; retry in {Minutes} min", toSend.Count, options.RetryMinutes);
            return 0;
        }

        await repository.UpdateAsync(oltId, Ids(toSend), NotificationOutcome.Sent, now, null, cancellationToken);
        logger.LogInformation("E-mailed {Count} notifications to {Recipients} recipients: {Subject}", toSend.Count, options.Recipients.Count, message.Subject);
        return toSend.Count;
    }

    private static List<long> Ids(IEnumerable<PendingNotification> items) => items.Select(i => i.Id).ToList();

    private static string Truncate(string value, int max) => value.Length <= max ? value : value[..max];
}
