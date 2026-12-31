using Microsoft.Extensions.Options;
using VSOL.SNMP.Core.Notifications;

namespace VSOL.SNMP.Worker;

/// <summary>
/// Checks the notification outbox every Notifications:CheckIntervalSeconds and e-mails new events.
/// Registered only when Notifications:Enabled is true. Errors are logged; the next check retries.
/// </summary>
public sealed class NotificationWorker(
    NotificationDispatcher dispatcher,
    IOptions<NotificationOptions> options,
    ILogger<NotificationWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var settings = options.Value;
        logger.LogInformation("E-mail notifications on: {Recipients} recipients, alert types {Types}, checked every {Seconds} s",
            settings.Recipients.Count, string.Join(",", settings.EffectiveAlertTypes), settings.CheckIntervalSeconds);
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(settings.CheckIntervalSeconds));
        try
        {
            do
            {
                try
                {
                    await dispatcher.RunOnceAsync(stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    // Typically the database is unavailable; pending notifications stay queued.
                    logger.LogError(ex, "Notification check failed; will retry at the next interval");
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }
}
