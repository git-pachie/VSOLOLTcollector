using System.Data;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using VSOL.SNMP.Core;
using VSOL.SNMP.Core.Conversion;
using VSOL.SNMP.Core.Mapping;
using VSOL.SNMP.Core.Notifications;
using VSOL.SNMP.Core.Polling;

namespace VSOL.SNMP.Infrastructure.Sql;

/// <summary>
/// SQL Server persistence through stored procedures. Each scope is sent as one JSON batch (a single round trip).
/// All procedures are idempotent for the same PolledAtUtc, so SqlClient's transient-error retry is safe.
/// </summary>
public sealed class SqlSnmpRepository(string connectionString) : ISnmpRepository, INotificationRepository
{
    private static readonly SqlRetryLogicBaseProvider Retry = SqlConfigurableRetryFactory.CreateExponentialRetryProvider(
        new SqlRetryLogicOption { NumberOfTries = 4, DeltaTime = TimeSpan.FromSeconds(2), MaxTimeInterval = TimeSpan.FromSeconds(30) });

    private static readonly JsonSerializerOptions Json = new() { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };

    public async Task<int> EnsureOltAsync(string instanceName, string managementIp, CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = Procedure(connection, "dbo.usp_SnmpEnsureOlt");
        command.Parameters.Add("@InstanceName", SqlDbType.NVarChar, 100).Value = instanceName;
        command.Parameters.Add("@ManagementIp", SqlDbType.VarChar, 45).Value = managementIp;
        var id = command.Parameters.Add("@OltId", SqlDbType.Int);
        id.Direction = ParameterDirection.Output;
        await command.ExecuteNonQueryAsync(cancellationToken);
        return (int)id.Value;
    }

    public async Task SyncOidMappingsAsync(int oltId, IReadOnlyList<OidMapping> mappings, CancellationToken cancellationToken)
    {
        var payload = mappings.Select(m => new
        {
            Scope = m.Scope.ToString(), m.Property, m.Oid, Conversion = m.Conversion.ToString(), m.Scale, m.Offset,
            m.Unit, m.ValidationStatus, m.Enabled, Notes = Truncate(m.Notes, 400)
        });
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = Procedure(connection, "dbo.usp_SnmpSyncOidMappings");
        command.Parameters.Add("@OltId", SqlDbType.Int).Value = oltId;
        command.Parameters.Add("@Mappings", SqlDbType.NVarChar, -1).Value = JsonSerializer.Serialize(payload, Json);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task SaveOltPollAsync(int oltId, DateTime polledAtUtc, bool reachable, IReadOnlyDictionary<string, ConvertedValue> values, string? error, CancellationToken cancellationToken)
    {
        var payload = new Dictionary<string, object?>();
        AddValues(payload, values);
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = Procedure(connection, "dbo.usp_SnmpSaveOltPoll");
        command.Parameters.Add("@OltId", SqlDbType.Int).Value = oltId;
        command.Parameters.Add("@PolledAtUtc", SqlDbType.DateTime2).Value = polledAtUtc;
        command.Parameters.Add("@IsReachable", SqlDbType.Bit).Value = reachable;
        command.Parameters.Add("@Values", SqlDbType.NVarChar, -1).Value = JsonSerializer.Serialize(payload, Json);
        command.Parameters.Add("@Error", SqlDbType.NVarChar, 1000).Value = (object?)Truncate(error, 1000) ?? DBNull.Value;
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public Task SavePonPollAsync(int oltId, DateTime polledAtUtc, IReadOnlyList<RowData> rows, CancellationToken cancellationToken) =>
        SaveRowsAsync("dbo.usp_SnmpSavePonPoll", "@Ports", oltId, polledAtUtc, rows.Select(r =>
        {
            var row = new Dictionary<string, object?> { ["PonIndex"] = r.PonIndex };
            AddValues(row, r.Values);
            return row;
        }), cancellationToken);

    public Task SaveOnuPollAsync(int oltId, DateTime polledAtUtc, IReadOnlyList<RowData> rows, CancellationToken cancellationToken) =>
        SaveRowsAsync("dbo.usp_SnmpSaveOnuPoll", "@Onus", oltId, polledAtUtc, rows.Where(r => r.OnuIndex is not null).Select(r =>
        {
            var row = new Dictionary<string, object?>();
            AddValues(row, r.Values);
            // Identity fields come from the row, not from raw column values.
            row["PonIndex"] = r.PonIndex;
            row["OnuIndex"] = r.OnuIndex;
            row["SerialNumber"] = r.SerialNumber;
            row.Remove("PonIndexRaw");
            row.Remove("OnuIndexRaw");
            // Collector-only inputs are never persisted (auth info can be a LOID or password in other auth modes).
            foreach (var key in new[] { "AuthInfo", "AuthInfoRaw", "AuthMode", "AuthModeRaw" }) row.Remove(key);
            row["Alerts"] = r.Alerts.Select(a => new { a.Type, a.Severity, a.Message }).ToList();
            return row;
        }), cancellationToken);

    public async Task MarkStaleAsync(int oltId, MappingScope scope, CancellationToken cancellationToken)
    {
        if (scope == MappingScope.Olt) throw new ArgumentOutOfRangeException(nameof(scope), "Only Pon and Onu rows can be marked stale.");
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = Procedure(connection, "dbo.usp_SnmpMarkStale");
        command.Parameters.Add("@OltId", SqlDbType.Int).Value = oltId;
        command.Parameters.Add("@Scope", SqlDbType.VarChar, 10).Value = scope.ToString();
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task LogPollAsync(PollLogEntry entry, CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = Procedure(connection, "dbo.usp_SnmpLogPoll");
        command.Parameters.Add("@OltId", SqlDbType.Int).Value = entry.OltId;
        command.Parameters.Add("@StartedAtUtc", SqlDbType.DateTime2).Value = entry.StartedAtUtc;
        command.Parameters.Add("@CompletedAtUtc", SqlDbType.DateTime2).Value = entry.CompletedAtUtc;
        command.Parameters.Add("@Outcome", SqlDbType.VarChar, 20).Value = entry.Outcome.ToString();
        command.Parameters.Add("@PonCount", SqlDbType.Int).Value = (object?)entry.PonCount ?? DBNull.Value;
        command.Parameters.Add("@OnuCount", SqlDbType.Int).Value = (object?)entry.OnuCount ?? DBNull.Value;
        command.Parameters.Add("@RequestCount", SqlDbType.Int).Value = entry.Requests;
        command.Parameters.Add("@Message", SqlDbType.NVarChar, 1000).Value = (object?)Truncate(entry.Message, 1000) ?? DBNull.Value;
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<int> CleanupHistoryBatchAsync(int retentionDays, int batchSize, CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = Procedure(connection, "dbo.usp_SnmpCleanupHistory");
        command.CommandTimeout = 300;
        command.Parameters.Add("@RetentionDays", SqlDbType.Int).Value = retentionDays;
        command.Parameters.Add("@BatchSize", SqlDbType.Int).Value = batchSize;
        var deleted = command.Parameters.Add("@Deleted", SqlDbType.Int);
        deleted.Direction = ParameterDirection.Output;
        await command.ExecuteNonQueryAsync(cancellationToken);
        return (int)deleted.Value;
    }

    public async Task<IReadOnlyList<PendingNotification>> GetPendingAsync(int oltId, DateTime retryBeforeUtc, int maxRows, CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = Procedure(connection, "dbo.usp_SnmpGetPendingNotifications");
        command.Parameters.Add("@OltId", SqlDbType.Int).Value = oltId;
        command.Parameters.Add("@RetryBeforeUtc", SqlDbType.DateTime2).Value = retryBeforeUtc;
        command.Parameters.Add("@MaxRows", SqlDbType.Int).Value = maxRows;
        var result = new List<PendingNotification>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            result.Add(new PendingNotification(
                Id: reader.GetInt64(reader.GetOrdinal("NotificationId")),
                EventType: reader.GetString(reader.GetOrdinal("EventType")),
                AlertType: reader.GetString(reader.GetOrdinal("AlertType")),
                Severity: reader.GetString(reader.GetOrdinal("Severity")),
                Message: reader.GetString(reader.GetOrdinal("Message")),
                OccurredAtUtc: DateTime.SpecifyKind(reader.GetDateTime(reader.GetOrdinal("OccurredAtUtc")), DateTimeKind.Utc),
                Attempts: reader.GetInt32(reader.GetOrdinal("Attempts")),
                PonIndex: Get<int>(reader, "PonIndex"),
                OnuIndex: Get<int>(reader, "OnuIndex"),
                SerialNumber: GetText(reader, "SerialNumber"),
                OnuName: GetText(reader, "OnuName"),
                OnuStatus: GetText(reader, "OnuStatus"),
                RxPowerDbm: Get<decimal>(reader, "RxPowerDbm"),
                TxPowerDbm: Get<decimal>(reader, "TxPowerDbm")));
        }
        return result;

        static T? Get<T>(SqlDataReader r, string name) where T : struct
        {
            var i = r.GetOrdinal(name);
            return r.IsDBNull(i) ? null : r.GetFieldValue<T>(i);
        }
        static string? GetText(SqlDataReader r, string name)
        {
            var i = r.GetOrdinal(name);
            return r.IsDBNull(i) ? null : r.GetString(i);
        }
    }

    public async Task UpdateAsync(int oltId, IReadOnlyCollection<long> ids, NotificationOutcome outcome, DateTime attemptAtUtc, string? error, CancellationToken cancellationToken)
    {
        if (ids.Count == 0) return;
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = Procedure(connection, "dbo.usp_SnmpUpdateNotifications");
        command.Parameters.Add("@OltId", SqlDbType.Int).Value = oltId;
        command.Parameters.Add("@Ids", SqlDbType.NVarChar, -1).Value = JsonSerializer.Serialize(ids);
        command.Parameters.Add("@Outcome", SqlDbType.VarChar, 10).Value = outcome.ToString();
        command.Parameters.Add("@AttemptAtUtc", SqlDbType.DateTime2).Value = attemptAtUtc;
        command.Parameters.Add("@Error", SqlDbType.NVarChar, 400).Value = (object?)Truncate(error, 400) ?? DBNull.Value;
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private async Task SaveRowsAsync(string procedure, string parameter, int oltId, DateTime polledAtUtc,
        IEnumerable<Dictionary<string, object?>> rows, CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = Procedure(connection, procedure);
        command.Parameters.Add("@OltId", SqlDbType.Int).Value = oltId;
        command.Parameters.Add("@PolledAtUtc", SqlDbType.DateTime2).Value = polledAtUtc;
        command.Parameters.Add(parameter, SqlDbType.NVarChar, -1).Value = JsonSerializer.Serialize(rows.ToList(), Json);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <summary>Converted value under the property name, raw value under "&lt;Property&gt;Raw" (Status: "StatusRaw").</summary>
    private static void AddValues(Dictionary<string, object?> target, IReadOnlyDictionary<string, ConvertedValue> values)
    {
        foreach (var (property, value) in values)
        {
            target[property] = value.Value;
            target[property + "Raw"] = Truncate(value.Raw, 64);
        }
    }

    private async Task<SqlConnection> OpenAsync(CancellationToken cancellationToken)
    {
        var connection = new SqlConnection(connectionString) { RetryLogicProvider = Retry };
        await connection.OpenAsync(cancellationToken);
        return connection;
    }

    private static SqlCommand Procedure(SqlConnection connection, string name) =>
        new(name, connection) { CommandType = CommandType.StoredProcedure, CommandTimeout = 120, RetryLogicProvider = Retry };

    private static string? Truncate(string? value, int max) => value is null || value.Length <= max ? value : value[..max];
}
