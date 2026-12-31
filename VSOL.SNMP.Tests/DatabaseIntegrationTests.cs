using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using VSOL.SNMP.Core;
using VSOL.SNMP.Core.Conversion;
using VSOL.SNMP.Core.Mapping;
using VSOL.SNMP.Core.Notifications;
using VSOL.SNMP.Core.Onu;
using VSOL.SNMP.Core.Polling;
using VSOL.SNMP.Infrastructure.Sql;

namespace VSOL.SNMP.Tests;

/// <summary>
/// Runs against the development database from user-secrets (ConnectionStrings:SnmpDb) or the environment
/// variable VSOL_ConnectionStrings__SnmpDb. Skipped when neither is set. Each test registers its own OLT
/// instance ("it-...") and deletes only that instance's rows afterwards.
/// </summary>
public sealed class DatabaseIntegrationTests : IAsyncLifetime
{
    private static readonly string? ConnectionString = new ConfigurationBuilder()
        .AddUserSecrets("35941915-6f0b-49db-8a42-e58d291b4340")
        .AddEnvironmentVariables("VSOL_")
        .Build()
        .GetConnectionString("SnmpDb");

    private readonly string _instance = $"it-{Guid.NewGuid():N}"[..30];
    private SqlSnmpRepository _repository = null!;
    private int _oltId;

    private static readonly DateTime T0 = new(2025, 6, 1, 10, 0, 0, DateTimeKind.Utc);

    public async Task InitializeAsync()
    {
        if (ConnectionString is null) return;
        _repository = new SqlSnmpRepository(ConnectionString);
        _oltId = await _repository.EnsureOltAsync(_instance, "192.0.2.10", CancellationToken.None);
    }

    public async Task DisposeAsync()
    {
        if (ConnectionString is null || _oltId == 0) return;
        // Test data only: every delete is scoped to this test's OltId.
        await ExecuteAsync("""
            DELETE FROM dbo.SnmpNotifications WHERE OltId = @OltId;
            DELETE a FROM dbo.SnmpOnuAlerts a JOIN dbo.SnmpOnuInventory i ON i.OnuId = a.OnuId WHERE i.OltId = @OltId;
            DELETE h FROM dbo.SnmpOnuHistory h JOIN dbo.SnmpOnuInventory i ON i.OnuId = h.OnuId WHERE i.OltId = @OltId;
            DELETE c FROM dbo.SnmpOnuCurrentStatus c JOIN dbo.SnmpOnuInventory i ON i.OnuId = c.OnuId WHERE i.OltId = @OltId;
            DELETE FROM dbo.SnmpCustomerMapping WHERE OltId = @OltId OR SerialNumber LIKE 'ITST%';
            DELETE FROM dbo.SnmpOnuInventory WHERE OltId = @OltId;
            DELETE h FROM dbo.SnmpPonHistory h JOIN dbo.SnmpPonPorts p ON p.PonPortId = h.PonPortId WHERE p.OltId = @OltId;
            DELETE c FROM dbo.SnmpPonCurrentStatus c JOIN dbo.SnmpPonPorts p ON p.PonPortId = c.PonPortId WHERE p.OltId = @OltId;
            DELETE FROM dbo.SnmpPonPorts WHERE OltId = @OltId;
            DELETE FROM dbo.SnmpOltHistory WHERE OltId = @OltId;
            DELETE FROM dbo.SnmpOltCurrentStatus WHERE OltId = @OltId;
            DELETE FROM dbo.SnmpPollingLogs WHERE OltId = @OltId;
            DELETE FROM dbo.SnmpOidMappings WHERE OltId = @OltId;
            DELETE FROM dbo.SnmpOltDevices WHERE OltId = @OltId;
            """);
    }

    private static void RequireDatabase() =>
        Skip.If(ConnectionString is null, "No development connection string (ConnectionStrings:SnmpDb) configured.");

    private static ConvertedValue V(object? value, string? raw = null) => new(raw ?? value?.ToString() ?? "", value);

    private static RowData Onu(int pon, int onu, string? serial, string status = "Online", decimal? rx = -18.5m, decimal? inOctets = null)
    {
        var row = new RowData { IndexKey = $"{pon}.{onu}", PonIndex = pon, OnuIndex = onu, SerialNumber = serial };
        row.Values["Status"] = V(status, status == "Online" ? "1" : "2");
        if (rx is not null) row.Values["RxPowerDbm"] = V(rx);
        if (inOctets is not null) row.Values["InOctets"] = V(inOctets);
        row.Values["Name"] = V($"onu-{pon}-{onu}");
        return row;
    }

    [SkippableFact]
    public async Task EnsureOlt_is_idempotent()
    {
        RequireDatabase();
        Assert.Equal(_oltId, await _repository.EnsureOltAsync(_instance, "192.0.2.11", CancellationToken.None));
        Assert.Equal("192.0.2.11", await ScalarAsync<string>("SELECT ManagementIp FROM dbo.SnmpOltDevices WHERE OltId = @OltId"));
    }

    [SkippableFact]
    public async Task Olt_poll_saves_current_and_history_idempotently_and_unreachable_keeps_readings()
    {
        RequireDatabase();
        var values = new Dictionary<string, ConvertedValue>
        {
            ["Model"] = V("V1600GT"), ["FirmwareVersion"] = V("V1.0.1R"), ["UptimeTicks"] = V(3594097765m), ["DeviceUptimeSeconds"] = V(947301m)
        };
        await _repository.SaveOltPollAsync(_oltId, T0, true, values, null, CancellationToken.None);
        await _repository.SaveOltPollAsync(_oltId, T0, true, values, null, CancellationToken.None); // retry
        await _repository.SaveOnuPollAsync(_oltId, T0, [Onu(1, 1, "ITST0000AAA1")], CancellationToken.None);

        Assert.Equal(1, await ScalarAsync<int>("SELECT COUNT(*) FROM dbo.SnmpOltHistory WHERE OltId = @OltId"));
        Assert.Equal("V1600GT", await ScalarAsync<string>("SELECT Model FROM dbo.SnmpOltDevices WHERE OltId = @OltId"));
        Assert.Equal(947301L, await ScalarAsync<long>("SELECT DeviceUptimeSeconds FROM dbo.vw_SnmpOltStatus WHERE OltId = @OltId"));

        await _repository.SaveOltPollAsync(_oltId, T0.AddMinutes(5), false, new Dictionary<string, ConvertedValue>(), "timeout", CancellationToken.None);

        Assert.False(await ScalarAsync<bool>("SELECT IsReachable FROM dbo.SnmpOltCurrentStatus WHERE OltId = @OltId"));
        Assert.Equal(947301L, await ScalarAsync<long>("SELECT DeviceUptimeSeconds FROM dbo.SnmpOltCurrentStatus WHERE OltId = @OltId"));
        Assert.Equal(T0, await ScalarAsync<DateTime>("SELECT LastSuccessAtUtc FROM dbo.SnmpOltCurrentStatus WHERE OltId = @OltId"));
        // ONU readings are kept and flagged stale; status stays as last reported (never forced offline).
        Assert.Equal("Stale|Online", await ScalarAsync<string>(
            "SELECT DisplayStatus + '|' + Status FROM dbo.vw_SnmpOnuStatus WHERE OltId = @OltId"));
    }

    [SkippableFact]
    public async Task Onu_poll_computes_bandwidth_dedupes_history_and_marks_missing_onus_stale()
    {
        RequireDatabase();
        await _repository.SaveOnuPollAsync(_oltId, T0, [Onu(1, 1, "ITST0000AAA1", inOctets: 1_000_000), Onu(1, 2, "ITST0000AAA2")], CancellationToken.None);
        var second = T0.AddSeconds(300);
        await _repository.SaveOnuPollAsync(_oltId, second, [Onu(1, 1, "ITST0000AAA1", inOctets: 4_750_000)], CancellationToken.None);
        await _repository.SaveOnuPollAsync(_oltId, second, [Onu(1, 1, "ITST0000AAA1", inOctets: 4_750_000)], CancellationToken.None); // retry

        // (4,750,000 - 1,000,000) octets * 8 / 300 s = 100,000 bit/s
        Assert.Equal(100_000m, await ScalarAsync<decimal>(
            "SELECT InBps FROM dbo.vw_SnmpOnuStatus WHERE OltId = @OltId AND SerialNumber = 'ITST0000AAA1'"));
        Assert.Equal(2, await ScalarAsync<int>(
            "SELECT COUNT(*) FROM dbo.SnmpOnuHistory h JOIN dbo.SnmpOnuInventory i ON i.OnuId = h.OnuId WHERE i.OltId = @OltId AND i.SerialNumber = 'ITST0000AAA1'"));
        Assert.Equal(100_000m, await ScalarAsync<decimal>(
            "SELECT h.InBps FROM dbo.SnmpOnuHistory h JOIN dbo.SnmpOnuInventory i ON i.OnuId = h.OnuId WHERE i.OltId = @OltId AND h.PolledAtUtc = @At", ("@At", second)));
        Assert.True(await ScalarAsync<bool>(
            "SELECT IsStale FROM dbo.vw_SnmpOnuStatus WHERE OltId = @OltId AND SerialNumber = 'ITST0000AAA2'"));
        Assert.Equal("Online", await ScalarAsync<string>(
            "SELECT Status FROM dbo.vw_SnmpOnuStatus WHERE OltId = @OltId AND SerialNumber = 'ITST0000AAA2'"));
    }

    [SkippableFact]
    public async Task Counter_reset_gives_null_bandwidth_not_negative()
    {
        RequireDatabase();
        await _repository.SaveOnuPollAsync(_oltId, T0, [Onu(1, 1, "ITST0000AAA1", inOctets: 9_000_000)], CancellationToken.None);
        await _repository.SaveOnuPollAsync(_oltId, T0.AddMinutes(5), [Onu(1, 1, "ITST0000AAA1", inOctets: 100)], CancellationToken.None);
        Assert.Null(await ScalarAsync<object>("SELECT InBps FROM dbo.vw_SnmpOnuStatus WHERE OltId = @OltId"));
    }

    [SkippableFact]
    public async Task Serial_is_primary_identity_when_onu_id_changes()
    {
        RequireDatabase();
        await _repository.SaveOnuPollAsync(_oltId, T0, [Onu(1, 5, "ITST0000AAA1")], CancellationToken.None);
        await _repository.SaveOnuPollAsync(_oltId, T0.AddMinutes(5), [Onu(1, 9, "ITST0000AAA1")], CancellationToken.None);

        Assert.Equal(1, await ScalarAsync<int>("SELECT COUNT(*) FROM dbo.SnmpOnuInventory WHERE OltId = @OltId"));
        Assert.Equal(9, await ScalarAsync<int>("SELECT OnuIndex FROM dbo.SnmpOnuInventory WHERE OltId = @OltId"));
    }

    [SkippableFact]
    public async Task Onu_without_serial_uses_slot_then_adopts_serial_when_seen()
    {
        RequireDatabase();
        await _repository.SaveOnuPollAsync(_oltId, T0, [Onu(2, 1, null)], CancellationToken.None);
        await _repository.SaveOnuPollAsync(_oltId, T0.AddMinutes(5), [Onu(2, 1, null)], CancellationToken.None);
        await _repository.SaveOnuPollAsync(_oltId, T0.AddMinutes(10), [Onu(2, 1, "ITST0000BBB1")], CancellationToken.None);

        Assert.Equal(1, await ScalarAsync<int>("SELECT COUNT(*) FROM dbo.SnmpOnuInventory WHERE OltId = @OltId"));
        Assert.Equal("ITST0000BBB1", await ScalarAsync<string>("SELECT SerialNumber FROM dbo.SnmpOnuInventory WHERE OltId = @OltId"));
        Assert.Equal(3, await ScalarAsync<int>(
            "SELECT COUNT(*) FROM dbo.SnmpOnuHistory h JOIN dbo.SnmpOnuInventory i ON i.OnuId = h.OnuId WHERE i.OltId = @OltId"));
    }

    [SkippableFact]
    public async Task Alerts_are_raised_once_and_cleared_when_condition_ends()
    {
        RequireDatabase();
        var low = Onu(1, 1, "ITST0000AAA1", rx: -29m);
        low.Alerts.Add(new AlertData("LowRxPower", "Warning", "low"));
        await _repository.SaveOnuPollAsync(_oltId, T0, [low], CancellationToken.None);
        await _repository.SaveOnuPollAsync(_oltId, T0.AddMinutes(5), [low], CancellationToken.None);

        Assert.Equal(1, await ScalarAsync<int>("SELECT COUNT(*) FROM dbo.vw_SnmpOnuActiveAlerts WHERE OltId = @OltId"));
        Assert.Equal(1, await ScalarAsync<int>("SELECT ActiveAlertCount FROM dbo.vw_SnmpOnuStatus WHERE OltId = @OltId"));

        await _repository.SaveOnuPollAsync(_oltId, T0.AddMinutes(10), [Onu(1, 1, "ITST0000AAA1", rx: -20m)], CancellationToken.None);

        Assert.Equal(0, await ScalarAsync<int>("SELECT COUNT(*) FROM dbo.vw_SnmpOnuActiveAlerts WHERE OltId = @OltId"));
        Assert.Equal(T0.AddMinutes(10), await ScalarAsync<DateTime>(
            "SELECT a.ClearedAtUtc FROM dbo.SnmpOnuAlerts a JOIN dbo.SnmpOnuInventory i ON i.OnuId = a.OnuId WHERE i.OltId = @OltId"));
    }

    [SkippableFact]
    public async Task Pon_poll_saves_ports_and_stale_flag()
    {
        RequireDatabase();
        var pon1 = new RowData { IndexKey = "1", PonIndex = 1 };
        pon1.Values["Name"] = V("GPON0/1");
        pon1.Values["OperStatus"] = V("Up", "1");
        pon1.Values["OutOctets"] = V(1_000m);
        var pon2 = new RowData { IndexKey = "2", PonIndex = 2 };
        await _repository.SavePonPollAsync(_oltId, T0, [pon1, pon2], CancellationToken.None);
        pon1.Values["OutOctets"] = V(1_000m + 37_500_000m);
        await _repository.SavePonPollAsync(_oltId, T0.AddSeconds(300), [pon1], CancellationToken.None);

        Assert.Equal(1_000_000m, await ScalarAsync<decimal>("SELECT OutBps FROM dbo.vw_SnmpPonStatus WHERE OltId = @OltId AND PonIndex = 1"));
        Assert.True(await ScalarAsync<bool>("SELECT IsStale FROM dbo.vw_SnmpPonStatus WHERE OltId = @OltId AND PonIndex = 2"));

        await _repository.MarkStaleAsync(_oltId, MappingScope.Pon, CancellationToken.None);
        Assert.True(await ScalarAsync<bool>("SELECT IsStale FROM dbo.vw_SnmpPonStatus WHERE OltId = @OltId AND PonIndex = 1"));
    }

    [SkippableFact]
    public async Task Customer_mapping_matches_serial_first_then_slot()
    {
        RequireDatabase();
        await _repository.SaveOnuPollAsync(_oltId, T0, [Onu(1, 1, "ITST0000AAA1"), Onu(1, 2, null)], CancellationToken.None);
        // Hex form of "ITST" + 0000AAA1, normalised by the procedure.
        await ExecuteAsync("EXEC dbo.usp_SnmpSetCustomerMapping @SerialNumber = '495453540000aaa1', @CustomerRef = N'CUST-1'");
        await ExecuteAsync("EXEC dbo.usp_SnmpSetCustomerMapping @OltId = @OltId, @PonIndex = 1, @OnuIndex = 2, @CustomerRef = N'CUST-2'");

        Assert.Equal("CUST-1|Serial", await ScalarAsync<string>(
            "SELECT CustomerRef + '|' + CustomerMatchedBy FROM dbo.vw_SnmpOnuStatus WHERE OltId = @OltId AND OnuIndex = 1"));
        Assert.Equal("CUST-2|Slot", await ScalarAsync<string>(
            "SELECT CustomerRef + '|' + CustomerMatchedBy FROM dbo.vw_SnmpOnuStatus WHERE OltId = @OltId AND OnuIndex = 2"));
        Assert.Equal(1, await ScalarAsync<int>("SELECT COUNT(*) FROM (SELECT 1 AS x FROM dbo.vw_SnmpOnuStatus WHERE OltId = @OltId AND CustomerRef = N'CUST-1') t"));
    }

    [SkippableTheory]
    [InlineData("MHEGe971c0e9")]
    [InlineData("vsol-1234 abcd")]
    [InlineData("56534F4C1234ABCD")]
    [InlineData("1234567890ABCDEF")]
    [InlineData("hwtc:07:6c:09:bf")]
    public async Task Sql_serial_normalisation_matches_csharp(string input)
    {
        RequireDatabase();
        var sql = await ScalarAsync<string>("SELECT dbo.fn_SnmpNormalizeSerial(@S)", ("@S", input));
        Assert.Equal(SerialNormalizer.Normalize(input), sql);
    }

    [SkippableFact]
    public async Task Web_procedures_return_rows_and_validate_ranges()
    {
        RequireDatabase();
        await _repository.SaveOnuPollAsync(_oltId, T0, [Onu(1, 1, "ITST0000AAA1")], CancellationToken.None);
        Assert.Equal(1, await CountRowsAsync("EXEC dbo.usp_SnmpGetOnuStatus @OltId = @OltId"));
        Assert.Equal(1, await CountRowsAsync("EXEC dbo.usp_SnmpGetOnuStatus @SerialNumber = 'itst-0000aaa1'"));
        var onuId = await ScalarAsync<int>("SELECT OnuId FROM dbo.SnmpOnuInventory WHERE OltId = @OltId");
        Assert.Equal(1, await CountRowsAsync($"EXEC dbo.usp_SnmpGetOnuHistory @OnuId = {onuId}, @FromUtc = '2025-05-31', @ToUtc = '2025-06-02'"));
        Assert.Equal(1, await CountRowsAsync("EXEC dbo.usp_SnmpGetOltStatus @OltId = @OltId"));
        await Assert.ThrowsAsync<SqlException>(() => ExecuteAsync($"EXEC dbo.usp_SnmpGetOnuHistory @OnuId = {onuId}, @FromUtc = '2025-01-01', @ToUtc = '2025-12-31'"));
    }

    [SkippableFact]
    public async Task Retention_deletes_only_old_history_never_inventory_or_current()
    {
        RequireDatabase();
        var old = DateTime.UtcNow.AddDays(-400);
        old = new DateTime(old.Ticks - old.Ticks % TimeSpan.TicksPerSecond, DateTimeKind.Utc);
        var recent = DateTime.UtcNow.AddDays(-1);
        recent = new DateTime(recent.Ticks - recent.Ticks % TimeSpan.TicksPerSecond, DateTimeKind.Utc);
        await _repository.SaveOnuPollAsync(_oltId, old, [Onu(1, 1, "ITST0000AAA1")], CancellationToken.None);
        await _repository.SaveOnuPollAsync(_oltId, recent, [Onu(1, 1, "ITST0000AAA1")], CancellationToken.None);

        var deleted = 0;
        int batch;
        do { batch = await _repository.CleanupHistoryBatchAsync(365, 100, CancellationToken.None); deleted += batch; } while (batch > 0);

        Assert.True(deleted >= 1);
        Assert.Equal(1, await ScalarAsync<int>(
            "SELECT COUNT(*) FROM dbo.SnmpOnuHistory h JOIN dbo.SnmpOnuInventory i ON i.OnuId = h.OnuId WHERE i.OltId = @OltId"));
        Assert.Equal(1, await ScalarAsync<int>("SELECT COUNT(*) FROM dbo.SnmpOnuInventory WHERE OltId = @OltId"));
        Assert.Equal(1, await ScalarAsync<int>(
            "SELECT COUNT(*) FROM dbo.SnmpOnuCurrentStatus c JOIN dbo.SnmpOnuInventory i ON i.OnuId = c.OnuId WHERE i.OltId = @OltId"));
        await Assert.ThrowsAsync<SqlException>(() => _repository.CleanupHistoryBatchAsync(0, 100, CancellationToken.None));
    }

    [SkippableFact]
    public async Task Mapping_sync_and_poll_log_are_stored()
    {
        RequireDatabase();
        var mappings = new List<OidMapping>
        {
            new() { Scope = MappingScope.Onu, Property = "RxPowerDbm", Oid = "1.3.6.1.4.1.37950.1.1.6.1.1.3.1.7", Conversion = ConversionType.Scaled, Unit = "dBm", ValidationStatus = "Walk", Enabled = true },
            new() { Scope = MappingScope.Onu, Property = "DistanceM", Oid = "1.3.6.1.4.1.37950.1.1.6.1.1.4.1.9", Conversion = ConversionType.Integer, Enabled = false }
        };
        await _repository.SyncOidMappingsAsync(_oltId, mappings, CancellationToken.None);
        await _repository.SyncOidMappingsAsync(_oltId, mappings.Take(1).ToList(), CancellationToken.None);
        Assert.Equal(2, await ScalarAsync<int>("SELECT COUNT(*) FROM dbo.SnmpOidMappings WHERE OltId = @OltId"));
        Assert.Equal(1, await ScalarAsync<int>("SELECT COUNT(*) FROM dbo.SnmpOidMappings WHERE OltId = @OltId AND Enabled = 1"));

        var entry = new PollLogEntry(_oltId, T0, T0.AddSeconds(12.5), PollOutcome.Partial, 2, 14, 70, "Onu.Status walk stopped");
        await _repository.LogPollAsync(entry, CancellationToken.None);
        await _repository.LogPollAsync(entry, CancellationToken.None);
        Assert.Equal("Partial|12500", await ScalarAsync<string>(
            "SELECT Outcome + '|' + CAST(DurationMs AS varchar(10)) FROM dbo.SnmpPollingLogs WHERE OltId = @OltId"));
    }

    [SkippableFact]
    public async Task Coordinator_end_to_end_with_database()
    {
        RequireDatabase();
        var onu = Onu(1, 1, "ITST0000AAA1", status: "Offline", rx: null);
        var data = new PollData(true, new Dictionary<string, ConvertedValue> { ["SysName"] = V("gpon-olt_2GPON") }, null,
            new ScopeResult(true, [onu], null), [], 12);
        var coordinator = new PollingCoordinator(new StaticCollector(data), _repository, new PollingOptions { InstanceName = _instance },
            new AlertOptions(), [], "192.0.2.10", TimeProvider.System, NullLogger<PollingCoordinator>.Instance);

        var result = await coordinator.RunCycleAsync(CancellationToken.None);

        Assert.Equal(PollOutcome.Success, result.Outcome);
        Assert.Equal("Offline", await ScalarAsync<string>("SELECT DisplayStatus FROM dbo.vw_SnmpOnuStatus WHERE OltId = @OltId"));
        Assert.Equal("OnuOffline", await ScalarAsync<string>("SELECT AlertType FROM dbo.vw_SnmpOnuActiveAlerts WHERE OltId = @OltId"));
        Assert.Equal("Success", await ScalarAsync<string>("SELECT Outcome FROM dbo.SnmpPollingLogs WHERE OltId = @OltId"));
    }

    [SkippableFact]
    public async Task Alert_raise_and_clear_queue_one_notification_each_even_when_retried()
    {
        RequireDatabase();
        var low = Onu(1, 3, "ITST0000AAA1", rx: -29m);
        low.Alerts.Add(new AlertData("LowRxPower", "Warning", "ONU Rx power -29.00 dBm is below -27 dBm."));
        await _repository.SaveOnuPollAsync(_oltId, T0, [low], CancellationToken.None);
        await _repository.SaveOnuPollAsync(_oltId, T0, [low], CancellationToken.None);                 // retry
        await _repository.SaveOnuPollAsync(_oltId, T0.AddMinutes(5), [low], CancellationToken.None);  // still active
        var ok = Onu(1, 3, "ITST0000AAA1", rx: -20m);
        await _repository.SaveOnuPollAsync(_oltId, T0.AddMinutes(10), [ok], CancellationToken.None);
        await _repository.SaveOnuPollAsync(_oltId, T0.AddMinutes(10), [ok], CancellationToken.None);  // retry

        var pending = await _repository.GetPendingAsync(_oltId, DateTime.UtcNow, 100, CancellationToken.None);
        Assert.Equal(["Raised", "Cleared"], pending.Select(p => p.EventType));
        var raised = pending[0];
        Assert.Equal("LowRxPower", raised.AlertType);
        Assert.Equal(T0, raised.OccurredAtUtc);
        Assert.Equal((1, 3, "ITST0000AAA1", "onu-1-3"), (raised.PonIndex!.Value, raised.OnuIndex!.Value, raised.SerialNumber, raised.OnuName));
        Assert.Equal(-20m, raised.RxPowerDbm); // latest reading
    }

    [SkippableFact]
    public async Task Olt_reachability_changes_queue_notifications_once()
    {
        RequireDatabase();
        var none = new Dictionary<string, ConvertedValue>();
        await _repository.SaveOltPollAsync(_oltId, T0, true, none, null, CancellationToken.None);                       // first poll OK: nothing
        await _repository.SaveOltPollAsync(_oltId, T0.AddMinutes(5), false, none, "timeout", CancellationToken.None);   // down
        await _repository.SaveOltPollAsync(_oltId, T0.AddMinutes(5), false, none, "timeout", CancellationToken.None);   // retry
        await _repository.SaveOltPollAsync(_oltId, T0.AddMinutes(10), false, none, "timeout", CancellationToken.None);  // still down
        await _repository.SaveOltPollAsync(_oltId, T0.AddMinutes(15), true, none, null, CancellationToken.None);        // back

        var pending = await _repository.GetPendingAsync(_oltId, DateTime.UtcNow, 100, CancellationToken.None);
        Assert.Equal(["Raised", "Cleared"], pending.Select(p => p.EventType));
        Assert.All(pending, p => Assert.Equal("OltUnreachable", p.AlertType));
        Assert.Null(pending[0].PonIndex);
        Assert.Contains("timeout", pending[0].Message);
    }

    [SkippableFact]
    public async Task Notification_updates_sent_retry_and_retention()
    {
        RequireDatabase();
        await _repository.SaveOltPollAsync(_oltId, T0, false, new Dictionary<string, ConvertedValue>(), "timeout", CancellationToken.None); // first poll down
        var id = (await _repository.GetPendingAsync(_oltId, DateTime.UtcNow, 100, CancellationToken.None)).Single().Id;
        var attempt = new DateTime(2025, 6, 1, 10, 1, 0, DateTimeKind.Utc);

        await _repository.UpdateAsync(_oltId, [id], NotificationOutcome.Retry, attempt, "SmtpException: refused", CancellationToken.None);
        Assert.Empty(await _repository.GetPendingAsync(_oltId, attempt.AddMinutes(-5), 100, CancellationToken.None)); // waiting
        Assert.Single(await _repository.GetPendingAsync(_oltId, attempt, 100, CancellationToken.None));                 // due again
        Assert.Equal("Pending|1|SmtpException: refused", await ScalarAsync<string>(
            "SELECT Status + '|' + CAST(Attempts AS varchar(5)) + '|' + LastError FROM dbo.SnmpNotifications WHERE OltId = @OltId"));

        await _repository.UpdateAsync(_oltId, [id], NotificationOutcome.Sent, attempt.AddMinutes(5), null, CancellationToken.None);
        Assert.Empty(await _repository.GetPendingAsync(_oltId, DateTime.UtcNow, 100, CancellationToken.None));
        Assert.Equal("Sent|2", await ScalarAsync<string>(
            "SELECT Status + '|' + CAST(Attempts AS varchar(5)) FROM dbo.SnmpNotifications WHERE OltId = @OltId"));

        // Same window as the other retention test (365 days), so real dev data is never affected.
        await ExecuteAsync("UPDATE dbo.SnmpNotifications SET OccurredAtUtc = DATEADD(DAY, -400, SYSUTCDATETIME()) WHERE OltId = @OltId");
        int batch;
        do { batch = await _repository.CleanupHistoryBatchAsync(365, 1000, CancellationToken.None); } while (batch > 0);
        Assert.Equal(0, await ScalarAsync<int>("SELECT COUNT(*) FROM dbo.SnmpNotifications WHERE OltId = @OltId"));
        await Assert.ThrowsAsync<SqlException>(() => _repository.UpdateAsync(_oltId, [id], (NotificationOutcome)99, attempt, null, CancellationToken.None));
    }

    private sealed class StaticCollector(PollData data) : IOltCollector
    {
        public Task<PollData> CollectAsync(CancellationToken cancellationToken) => Task.FromResult(data);
    }

    private async Task<T> ScalarAsync<T>(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new SqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@OltId", _oltId);
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value);
        var result = await command.ExecuteScalarAsync();
        return result is DBNull or null ? default! : (T)result;
    }

    private async Task<int> CountRowsAsync(string sql)
    {
        await using var connection = new SqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@OltId", _oltId);
        await using var reader = await command.ExecuteReaderAsync();
        var count = 0;
        while (await reader.ReadAsync()) count++;
        return count;
    }

    private async Task ExecuteAsync(string sql)
    {
        await using var connection = new SqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@OltId", _oltId);
        await command.ExecuteNonQueryAsync();
    }
}
