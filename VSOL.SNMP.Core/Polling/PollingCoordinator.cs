using Microsoft.Extensions.Logging;
using VSOL.SNMP.Core.Alerts;
using VSOL.SNMP.Core.Conversion;
using VSOL.SNMP.Core.Mapping;
using VSOL.SNMP.Core.Onu;

namespace VSOL.SNMP.Core.Polling;

/// <summary>
/// Runs one polling cycle: collect from the OLT, then store. Rules:
/// - OLT unreachable: record it, mark PON and ONU rows stale, keep their last readings. Never mark ONUs offline.
/// - A table scope that did not complete: mark that scope stale and keep last readings.
/// - Offline is stored only when the OLT itself reports an ONU offline.
/// </summary>
public sealed class PollingCoordinator(
    IOltCollector collector,
    ISnmpRepository repository,
    PollingOptions polling,
    AlertOptions alerts,
    IReadOnlyList<OidMapping> mappings,
    string managementIp,
    TimeProvider time,
    ILogger<PollingCoordinator> logger)
{
    private int? _oltId;

    public async Task<PollCycleResult> RunCycleAsync(CancellationToken cancellationToken)
    {
        var started = time.GetUtcNow().UtcDateTime;
        // Second precision: history is unique per (row, PolledAtUtc), which makes retries idempotent.
        var polledAt = new DateTime(started.Ticks - started.Ticks % TimeSpan.TicksPerSecond, DateTimeKind.Utc);

        if (_oltId is null)
        {
            var id = await repository.EnsureOltAsync(polling.InstanceName, managementIp, cancellationToken);
            await repository.SyncOidMappingsAsync(id, mappings, cancellationToken);
            _oltId = id;
            logger.LogInformation("Registered OLT instance {Instance} as OltId {OltId}", polling.InstanceName, id);
        }
        var oltId = _oltId.Value;

        var data = await collector.CollectAsync(cancellationToken);
        var errors = data.Errors.ToList();
        int? ponCount = null, onuCount = null;
        PollOutcome outcome;

        if (!data.OltReachable)
        {
            await repository.SaveOltPollAsync(oltId, polledAt, false, new Dictionary<string, ConvertedValue>(), Summarise(errors), cancellationToken);
            outcome = PollOutcome.Unreachable;
            logger.LogWarning("OLT {Instance} unreachable; PON and ONU readings kept and marked stale. {Errors}", polling.InstanceName, Summarise(errors));
        }
        else
        {
            await repository.SaveOltPollAsync(oltId, polledAt, true, data.OltValues, errors.Count > 0 ? Summarise(errors) : null, cancellationToken);
            var complete = true;

            if (data.Pon is { Success: true } ponForCounts && data.Onu is { Success: true } onuForCounts)
                DerivePonCounts(ponForCounts.Rows, onuForCounts.Rows);

            if (data.Pon is { } pon)
            {
                if (pon.Success) { await repository.SavePonPollAsync(oltId, polledAt, pon.Rows, cancellationToken); ponCount = pon.Rows.Count; }
                else { await repository.MarkStaleAsync(oltId, MappingScope.Pon, cancellationToken); complete = false; }
            }

            if (data.Onu is { } onu)
            {
                if (onu.Success)
                {
                    foreach (var row in onu.Rows)
                    {
                        OnuRules.Apply(row);
                        row.Alerts.Clear();
                        row.Alerts.AddRange(AlertEvaluator.Evaluate(row, alerts));
                    }
                    await repository.SaveOnuPollAsync(oltId, polledAt, onu.Rows, cancellationToken);
                    onuCount = onu.Rows.Count;
                }
                else { await repository.MarkStaleAsync(oltId, MappingScope.Onu, cancellationToken); complete = false; }
            }

            outcome = complete && errors.Count == 0 ? PollOutcome.Success : PollOutcome.Partial;
            if (outcome == PollOutcome.Partial)
                logger.LogWarning("Poll of {Instance} partial: {Errors}", polling.InstanceName, Summarise(errors));
        }

        var completed = time.GetUtcNow().UtcDateTime;
        await repository.LogPollAsync(new PollLogEntry(oltId, started, completed, outcome, ponCount, onuCount, data.Requests, errors.Count > 0 ? Summarise(errors) : null), cancellationToken);
        logger.LogInformation("Poll of {Instance} finished: {Outcome}, PON {PonCount}, ONU {OnuCount}, {Requests} requests, {DurationMs} ms",
            polling.InstanceName, outcome, ponCount, onuCount, data.Requests, (int)(completed - started).TotalMilliseconds);
        return new PollCycleResult(outcome, ponCount, onuCount, errors);
    }

    /// <summary>
    /// Fills RegisteredOnus/OnlineOnus/OfflineOnus from the ONU rows of the same poll when no OID provides them.
    /// Raw value "derived" marks these as computed. Online/Offline counts need an ONU Status mapping.
    /// </summary>
    public static void DerivePonCounts(IReadOnlyList<RowData> ponRows, IReadOnlyList<RowData> onuRows)
    {
        foreach (var pon in ponRows)
        {
            var onus = onuRows.Where(o => o.PonIndex == pon.PonIndex).ToList();
            var statuses = onus.Select(o => o.Values.TryGetValue("Status", out var s) ? s.Text : null).ToList();
            var hasStatus = statuses.Any(s => s is not null);
            SetIfMissing(pon, "RegisteredOnus", onus.Count);
            if (hasStatus)
            {
                SetIfMissing(pon, "OnlineOnus", statuses.Count(s => string.Equals(s, "Online", StringComparison.OrdinalIgnoreCase)));
                SetIfMissing(pon, "OfflineOnus", statuses.Count(s => string.Equals(s, "Offline", StringComparison.OrdinalIgnoreCase)));
            }
        }

        static void SetIfMissing(RowData row, string property, int value)
        {
            if (!row.Values.ContainsKey(property)) row.Values[property] = new ConvertedValue("derived", (decimal)value);
        }
    }

    private static string Summarise(IReadOnlyList<string> errors)
    {
        var text = string.Join("; ", errors);
        return text.Length > 1000 ? text[..1000] : text;
    }
}
