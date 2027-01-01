using Serilog.Context;
using VSOL.SNMP.Core;
using VSOL.SNMP.Core.Polling;

namespace VSOL.SNMP.Worker;

/// <summary>
/// Polls one device: a cycle immediately, then every IntervalSeconds. One worker runs per device in SNMPDevices,
/// in parallel. Cycles of one device run one at a time; if a cycle takes longer than the interval, missed ticks are
/// skipped rather than queued. A failed cycle is logged and the next one runs on schedule; last good readings stay in
/// the database. Log lines carry the device's instance name.
/// </summary>
public sealed class PollingWorker(
    PollingCoordinator coordinator,
    PollingOptions polling,
    ILogger<PollingWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var _ = LogContext.PushProperty("Instance", polling.InstanceName);
        var interval = TimeSpan.FromSeconds(polling.IntervalSeconds);
        logger.LogInformation("Polling {Instance} every {Interval}", polling.InstanceName, interval);
        using var timer = new PeriodicTimer(interval);
        try
        {
            do
            {
                await RunOnceAsync(stoppingToken);
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            logger.LogInformation("Polling {Instance} stopped", polling.InstanceName);
        }
    }

    private async Task RunOnceAsync(CancellationToken stoppingToken)
    {
        try
        {
            await coordinator.RunCycleAsync(stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Typically the database is unavailable. Nothing is marked offline; the next cycle retries.
            logger.LogError(ex, "Polling cycle of {Instance} failed; will retry at the next interval", polling.InstanceName);
        }
    }
}
