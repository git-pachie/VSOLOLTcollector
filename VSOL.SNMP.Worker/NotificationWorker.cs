using Microsoft.Extensions.Options;
using Serilog.Context;
using VSOL.SNMP.Core.Notifications;

namespace VSOL.SNMP.Worker;

/// <summary>
/// Checks the notification outbox every Notifications:CheckIntervalSeconds and e-mails new events, one summary
/// e-mail per device. Registered only when Notifications:Enabled is true. Errors are logged; the next check retries.
/// </summary>
public sealed class NotificationWorker(
    IReadOnlyList<NotificationDispatcher> dispatchers,
    IOptions<NotificationOptions> options,
    ILogger<NotificationWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var settings = options.Value;
        logger.LogInformation("E-mail notifications on: {Recipients} recipients, alert types {Types}, checked every {Seconds} s for {Devices} devices",
            settings.Recipients.Count, string.Join(",", settings.EffectiveAlertTypes), settings.CheckIntervalSeconds, dispatchers.Count);
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(settings.CheckIntervalSeconds));
        try
        {
            do
            {
                foreach (var dispatcher in dispatchers)
                {
                    using var _ = LogContext.PushProperty("Instance", dispatcher.InstanceName);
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
                        logger.LogError(ex, "Notification check for {Instance} failed; will retry at the next interval", dispatcher.InstanceName);
                    }
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }
}
