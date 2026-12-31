using Microsoft.Extensions.Options;
using VSOL.SNMP.Core;

namespace VSOL.SNMP.Worker;

/// <summary>
/// Deletes history older than Retention:HistoryDays in batches of Retention:BatchSize, every
/// Retention:RunIntervalHours. Inventory and current-status rows are never deleted.
/// </summary>
public sealed class RetentionWorker(
    ISnmpRepository repository,
    IOptions<RetentionOptions> options,
    ILogger<RetentionWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var settings = options.Value;
        if (!settings.Enabled)
        {
            logger.LogInformation("History retention cleanup is disabled");
            return;
        }

        try
        {
            // Let the first poll run before cleanup.
            await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken);
            using var timer = new PeriodicTimer(TimeSpan.FromHours(settings.RunIntervalHours));
            do
            {
                await CleanupAsync(settings, stoppingToken);
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }

    public async Task<int> CleanupAsync(RetentionOptions settings, CancellationToken stoppingToken)
    {
        var total = 0;
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                var deleted = await repository.CleanupHistoryBatchAsync(settings.HistoryDays, settings.BatchSize, stoppingToken);
                total += deleted;
                if (deleted == 0) break;
                await Task.Delay(TimeSpan.FromMilliseconds(200), stoppingToken); // short pause between batches
            }
            logger.LogInformation("Retention cleanup removed {Rows} rows older than {Days} days", total, settings.HistoryDays);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            logger.LogError(ex, "Retention cleanup failed after removing {Rows} rows; will retry at the next run", total);
        }
        return total;
    }
}
