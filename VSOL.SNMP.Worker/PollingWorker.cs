using Microsoft.Extensions.Options;
using VSOL.SNMP.Core;
using VSOL.SNMP.Core.Polling;

namespace VSOL.SNMP.Worker;

/// <summary>
/// Runs a polling cycle immediately, then every Polling:IntervalSeconds. Cycles run one at a time; if a cycle
/// takes longer than the interval, missed ticks are skipped rather than queued. A failed cycle is logged and
/// the next one runs on schedule; last good readings stay in the database.
/// </summary>
public sealed class PollingWorker(
    PollingCoordinator coordinator,
    IOptions<PollingOptions> polling,
    ILogger<PollingWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = TimeSpan.FromSeconds(polling.Value.IntervalSeconds);
        logger.LogInformation("Polling {Instance} every {Interval}", polling.Value.InstanceName, interval);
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
            logger.LogInformation("Polling stopped");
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
            logger.LogError(ex, "Polling cycle failed; will retry at the next interval");
        }
    }
}
