using VSOL.SNMP.Core.Conversion;
using VSOL.SNMP.Core.Mapping;
using VSOL.SNMP.Core.Polling;

namespace VSOL.SNMP.Core;

/// <summary>Reads one OLT. Implementations are read-only.</summary>
public interface IOltCollector
{
    Task<PollData> CollectAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Persistence for polling results. Every save is idempotent for the same OLT and PolledAtUtc,
/// so a retried call never duplicates history.
/// </summary>
public interface ISnmpRepository
{
    Task<int> EnsureOltAsync(string instanceName, string managementIp, CancellationToken cancellationToken);
    Task SyncOidMappingsAsync(int oltId, IReadOnlyList<OidMapping> mappings, CancellationToken cancellationToken);
    Task SaveOltPollAsync(int oltId, DateTime polledAtUtc, bool reachable, IReadOnlyDictionary<string, ConvertedValue> values, string? error, CancellationToken cancellationToken);
    Task SavePonPollAsync(int oltId, DateTime polledAtUtc, IReadOnlyList<RowData> rows, CancellationToken cancellationToken);
    Task SaveOnuPollAsync(int oltId, DateTime polledAtUtc, IReadOnlyList<RowData> rows, CancellationToken cancellationToken);
    Task MarkStaleAsync(int oltId, MappingScope scope, CancellationToken cancellationToken);
    Task LogPollAsync(PollLogEntry entry, CancellationToken cancellationToken);
    /// <summary>Deletes one batch of history older than the retention period. Returns rows deleted.</summary>
    Task<int> CleanupHistoryBatchAsync(int retentionDays, int batchSize, CancellationToken cancellationToken);
}
