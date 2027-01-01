using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using VSOL.SNMP.Core;
using VSOL.SNMP.Core.Alerts;
using VSOL.SNMP.Core.Conversion;
using VSOL.SNMP.Core.Mapping;
using VSOL.SNMP.Core.Onu;
using VSOL.SNMP.Core.Polling;

namespace VSOL.SNMP.Tests;

public class ValueConverterTests
{
    private static OidMapping Map(string property, ConversionType conversion, MappingScope scope = MappingScope.Onu) =>
        new() { Property = property, Scope = scope, Oid = "1.2.3", Conversion = conversion, Enabled = true };

    [Theory]
    [InlineData("-16.16", -16.16)]
    [InlineData("-7.73", -7.73)]
    [InlineData("2.58", 2.58)]
    [InlineData(" -21.555 ", -21.56)] // rounded to the column's 2 decimals
    public void Text_optical_values_in_dbm_are_parsed(string raw, double expected)
    {
        var result = ValueConverter.Convert(Map("RxPowerDbm", ConversionType.Scaled), new SnmpRawValue("OctetString", raw));
        Assert.Equal((decimal)expected, result.Number);
        Assert.Equal(raw, result.Raw);
    }

    [Fact]
    public void Invalid_sentinel_is_null_never_zero_and_raw_is_kept()
    {
        var mapping = Map("RxPowerDbm", ConversionType.Scaled);
        mapping.InvalidValues.Add("N/A");
        var result = ValueConverter.Convert(mapping, new SnmpRawValue("OctetString", "N/A"));
        Assert.Null(result.Value);
        Assert.Equal("N/A", result.Raw);
    }

    [Fact]
    public void Out_of_range_values_are_null()
    {
        var result = ValueConverter.Convert(Map("RxPowerDbm", ConversionType.Scaled), new SnmpRawValue("OctetString", "-400.00"));
        Assert.Null(result.Value);
    }

    [Fact]
    public void Scale_and_offset_are_applied_to_integers()
    {
        var mapping = Map("RxPowerDbm", ConversionType.Scaled);
        mapping.Scale = 0.01m;
        var result = ValueConverter.Convert(mapping, new SnmpRawValue("Integer32", "-2150", Number: -2150));
        Assert.Equal(-21.50m, result.Number);
    }

    [Fact]
    public void Milliwatt_values_convert_to_dbm()
    {
        var mapping = Map("RxPowerDbm", ConversionType.Log10Milliwatt);
        mapping.Scale = 0.0001m; // raw in 0.1 microwatt
        var result = ValueConverter.Convert(mapping, new SnmpRawValue("Integer32", "100", Number: 100)); // 0.01 mW
        Assert.Equal(-20.00m, result.Number);
        Assert.Null(ValueConverter.Convert(mapping, new SnmpRawValue("Integer32", "0", Number: 0)).Value);
    }

    [Fact]
    public void Status_uses_value_map_and_unknown_for_unmapped()
    {
        var mapping = Map("Status", ConversionType.Status);
        mapping.ValueMap["1"] = "Online";
        mapping.ValueMap["2"] = "Offline";
        Assert.Equal("Online", ValueConverter.Convert(mapping, new SnmpRawValue("Integer32", "1", Number: 1)).Text);
        var unknown = ValueConverter.Convert(mapping, new SnmpRawValue("Integer32", "9", Number: 9));
        Assert.Equal("Unknown", unknown.Text);
        Assert.Equal("9", unknown.Raw);
    }

    [Theory]
    [InlineData("b4:64:15:e6:81:07", "B4:64:15:E6:81:07")]
    [InlineData("B464.15E6.8107", "B4:64:15:E6:81:07")]
    [InlineData("not-a-mac", null)]
    [InlineData("B4-64-15-E6-81-07", "B4:64:15:E6:81:07")]
    public void Mac_text_is_normalised(string raw, string? expected) =>
        Assert.Equal(expected, ValueConverter.Convert(Map("MacAddress", ConversionType.MacAddress), new SnmpRawValue("OctetString", raw)).Text);

    [Fact]
    public void Mac_bytes_are_formatted() =>
        Assert.Equal("B4:64:15:E6:81:07", ValueConverter.Convert(Map("MacAddress", ConversionType.MacAddress),
            new SnmpRawValue("OctetString", "", [0xB4, 0x64, 0x15, 0xE6, 0x81, 0x07])).Text);

    [Theory]
    [InlineData("10 Days 23 Hours 8 Minutes 21 Seconds", 947301)]
    [InlineData("1 Day 0 Hours 0 Minutes 5 Seconds", 86405)]
    [InlineData("8 03:31:29", 703889)]
    [InlineData("03:03:59", 11039)]
    [InlineData("N/A", null)]
    [InlineData("", null)]
    public void Duration_text_parses_to_seconds(string text, int? expected) =>
        Assert.Equal(expected, (int?)ValueConverter.ParseDurationSeconds(text));

    [Fact]
    public void No_such_object_is_unavailable() =>
        Assert.Null(ValueConverter.Convert(Map("Name", ConversionType.Text), new SnmpRawValue("NoSuchObject", "")).Value);

    [Fact]
    public void Long_text_is_truncated_to_column_length()
    {
        var result = ValueConverter.Convert(Map("Status", ConversionType.Text), new SnmpRawValue("OctetString", new string('x', 50)));
        Assert.Equal(32, result.Text!.Length);
    }
}

public class SerialNormalizerTests
{
    [Theory]
    [InlineData("MHEGe971c0e9", "MHEGE971C0E9")]
    [InlineData("vsol-1234 abcd", "VSOL1234ABCD")]
    [InlineData("56534F4C1234ABCD", "VSOL1234ABCD")]
    [InlineData("4857544307 6C09BF", "HWTC076C09BF")]
    [InlineData("1234567890ABCDEF", "1234567890ABCDEF")] // hex but first 8 are not letters: kept as is
    [InlineData("  ", null)]
    [InlineData(null, null)]
    public void Text_forms_normalise(string? input, string? expected) => Assert.Equal(expected, SerialNormalizer.Normalize(input));

    [Fact]
    public void Binary_form_normalises() =>
        Assert.Equal("VSOL1234ABCD", SerialNormalizer.Normalize(null, [0x56, 0x53, 0x4F, 0x4C, 0x12, 0x34, 0xAB, 0xCD]));
}

public class OnuRulesTests
{
    private static RowData Row(string? serial, string? auth, string? mode = null, string status = "Online", string? rxRaw = null)
    {
        var row = new RowData { IndexKey = "2.2", PonIndex = 2, OnuIndex = 2, SerialNumber = serial };
        if (auth is not null) row.Values[OnuRules.AuthInfo] = new ConvertedValue(auth, auth);
        if (mode is not null) row.Values[OnuRules.AuthMode] = new ConvertedValue(mode, mode);
        row.Values["Status"] = new ConvertedValue(status, status);
        if (rxRaw is not null) row.Values["RxPowerDbm"] = new ConvertedValue(rxRaw, decimal.Parse(rxRaw, System.Globalization.CultureInfo.InvariantCulture));
        return row;
    }

    [Fact]
    public void Offline_onu_gets_serial_from_auth_info_and_auth_info_is_not_kept()
    {
        var row = Row(null, "GZTZ42c2f751");
        OnuRules.Apply(row);
        Assert.Equal("GZTZ42C2F751", row.SerialNumber);
        Assert.False(row.Values.ContainsKey(OnuRules.AuthInfo));
    }

    [Theory]
    [InlineData("loid-user-01", null)]   // not a GPON serial (LOID)
    [InlineData("GZTZ42c2f751", "LOID")] // auth mode is not SN
    public void Auth_info_is_not_used_unless_it_is_an_sn_serial(string auth, string? mode)
    {
        var row = Row(null, auth, mode);
        OnuRules.Apply(row);
        Assert.Null(row.SerialNumber);
        Assert.False(row.Values.ContainsKey(OnuRules.AuthInfo));
    }

    [Fact]
    public void Detail_serial_wins_over_auth_info()
    {
        var row = Row("MHEGE971C0E9", "XXXX00000000");
        OnuRules.Apply(row);
        Assert.Equal("MHEGE971C0E9", row.SerialNumber);
    }

    [Fact]
    public void Offline_onu_optical_placeholders_become_null_with_raw_kept()
    {
        var row = Row("GZTZ42C2F751", null, status: "Offline", rxRaw: "0.00");
        OnuRules.Apply(row);
        Assert.Null(row.Values["RxPowerDbm"].Value);
        Assert.Equal("0.00", row.Values["RxPowerDbm"].Raw);
    }

    [Fact]
    public void Online_onu_readings_are_kept()
    {
        var row = Row("YHTCBA1F54B0", null, rxRaw: "-4.11");
        OnuRules.Apply(row);
        Assert.Equal(-4.11m, row.Values["RxPowerDbm"].Number);
    }
}

public class AlertEvaluatorTests
{
    private static RowData Onu(string? status, decimal? rx)
    {
        var row = new RowData { IndexKey = "1.1", PonIndex = 1, OnuIndex = 1 };
        if (status is not null) row.Values["Status"] = new ConvertedValue(status, status);
        if (rx is not null) row.Values["RxPowerDbm"] = new ConvertedValue(rx.ToString()!, rx);
        return row;
    }

    [Fact]
    public void Healthy_onu_has_no_alerts() => Assert.Empty(AlertEvaluator.Evaluate(Onu("Online", -18m), new AlertOptions()));

    [Fact]
    public void Low_and_high_rx_raise_alerts()
    {
        Assert.Equal(AlertEvaluator.LowRxPower, Assert.Single(AlertEvaluator.Evaluate(Onu("Online", -28.5m), new AlertOptions())).Type);
        Assert.Equal(AlertEvaluator.HighRxPower, Assert.Single(AlertEvaluator.Evaluate(Onu("Online", -7.73m), new AlertOptions())).Type);
    }

    [Fact]
    public void Offline_raises_offline_only_and_ignores_rx()
    {
        var alert = Assert.Single(AlertEvaluator.Evaluate(Onu("Offline", -40m), new AlertOptions()));
        Assert.Equal(AlertEvaluator.OnuOffline, alert.Type);
    }

    [Fact]
    public void Disabled_alerts_return_nothing() =>
        Assert.Empty(AlertEvaluator.Evaluate(Onu("Offline", -30m), new AlertOptions { Enabled = false }));
}

public class OidMappingValidatorTests
{
    [Fact]
    public void Valid_mapping_passes() =>
        Assert.Empty(OidMappingValidator.Validate([new OidMapping { Scope = MappingScope.Onu, Property = "RxPowerDbm", Oid = "1.3.6.1.4.1.37950.1", Conversion = ConversionType.Scaled, Enabled = true }]));

    [Fact]
    public void Problems_are_reported()
    {
        var errors = OidMappingValidator.Validate([
            new OidMapping { Scope = MappingScope.Onu, Property = "NoSuchProperty", Oid = "1.2", Enabled = true },
            new OidMapping { Scope = MappingScope.Onu, Property = "RxPowerDbm", Oid = ".1.2", Conversion = ConversionType.Text, Enabled = true },
            new OidMapping { Scope = MappingScope.Onu, Property = "Status", Oid = "1.2", Conversion = ConversionType.Status, Enabled = true },
            new OidMapping { Scope = MappingScope.Olt, Property = "Model", Oid = "1.2", Enabled = true },
            new OidMapping { Scope = MappingScope.Olt, Property = "Model", Oid = "1.3", Enabled = true },
            new OidMapping { Scope = MappingScope.Olt, Property = "SysName", Oid = "1.2", IndexSource = IndexSource.IfIndex, Enabled = true }
        ]);
        Assert.Contains(errors, e => e.Contains("unknown property"));
        Assert.Contains(errors, e => e.Contains("leading dot"));
        Assert.Contains(errors, e => e.Contains("numeric property"));
        Assert.Contains(errors, e => e.Contains("ValueMap"));
        Assert.Contains(errors, e => e.Contains("more than one enabled"));
        Assert.Contains(errors, e => e.Contains("IndexSource must be Table"));
    }

    [Fact]
    public void Shipped_worker_configuration_is_valid()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "VSOL.SNMP.Worker", "appsettings.json");
        var config = new ConfigurationBuilder().AddJsonFile(Path.GetFullPath(path)).Build();
        var mappings = config.GetSection("OidMappings").Get<List<OidMapping>>()!;
        Assert.NotEmpty(mappings);
        Assert.Empty(OidMappingValidator.Validate(mappings));
        // Devices are valid; the only expected error is the community, which must never be in appsettings.json.
        var (devices, errors) = VSOL.SNMP.Worker.DeviceConfiguration.Load(config);
        Assert.Equal(["OLT1", "OLT2"], devices.Select(d => d.Name));
        Assert.All(errors, e => Assert.Contains("Community is not set", e));
        Assert.All(config.GetSection("SNMPDevices").GetChildren(), d => Assert.Null(d["CommunityName"]));
        Assert.Null(config["Snmp:Community"]);
        Assert.Null(config.GetConnectionString("SnmpDb"));
    }
}

public class PollingCoordinatorTests
{
    private sealed class FakeCollector(PollData data) : IOltCollector
    {
        public Task<PollData> CollectAsync(CancellationToken cancellationToken) => Task.FromResult(data);
    }

    private sealed class RecordingRepository : ISnmpRepository
    {
        public readonly List<string> Calls = [];
        public IReadOnlyList<RowData>? OnuRows;
        public IReadOnlyList<RowData>? PonRows;
        public PollLogEntry? Log;
        public DateTime? PolledAt;
        public Task<int> EnsureOltAsync(string i, string ip, CancellationToken c) { Calls.Add("Ensure"); return Task.FromResult(7); }
        public Task SyncOidMappingsAsync(int o, IReadOnlyList<OidMapping> m, CancellationToken c) { Calls.Add("Sync"); return Task.CompletedTask; }
        public Task SaveOltPollAsync(int o, DateTime p, bool r, IReadOnlyDictionary<string, ConvertedValue> v, string? e, CancellationToken c) { Calls.Add($"Olt:{r}"); PolledAt = p; return Task.CompletedTask; }
        public Task SavePonPollAsync(int o, DateTime p, IReadOnlyList<RowData> rows, CancellationToken c) { Calls.Add("Pon"); PonRows = rows; return Task.CompletedTask; }
        public Task SaveOnuPollAsync(int o, DateTime p, IReadOnlyList<RowData> rows, CancellationToken c) { Calls.Add("Onu"); OnuRows = rows; return Task.CompletedTask; }
        public Task MarkStaleAsync(int o, MappingScope s, CancellationToken c) { Calls.Add($"Stale:{s}"); return Task.CompletedTask; }
        public Task LogPollAsync(PollLogEntry entry, CancellationToken c) { Calls.Add("Log"); Log = entry; return Task.CompletedTask; }
        public Task<int> CleanupHistoryBatchAsync(int d, int b, CancellationToken c) => Task.FromResult(0);
    }

    private static readonly Dictionary<string, ConvertedValue> NoValues = [];

    private static RowData OnuRow(int pon, int onu, string status, decimal rx)
    {
        var row = new RowData { IndexKey = $"{pon}.{onu}", PonIndex = pon, OnuIndex = onu };
        row.Values["Status"] = new ConvertedValue(status == "Online" ? "1" : "2", status);
        row.Values["RxPowerDbm"] = new ConvertedValue(rx.ToString(), rx);
        return row;
    }

    private static (PollingCoordinator, RecordingRepository) Create(PollData data)
    {
        var repository = new RecordingRepository();
        var time = new FixedTime(new DateTimeOffset(2025, 1, 1, 10, 0, 0, 750, TimeSpan.Zero));
        var coordinator = new PollingCoordinator(new FakeCollector(data), repository, new PollingOptions { InstanceName = "test" },
            new AlertOptions(), [], "192.168.111.201", time, NullLogger<PollingCoordinator>.Instance);
        return (coordinator, repository);
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    [Fact]
    public async Task Unreachable_olt_is_recorded_and_onus_are_not_touched()
    {
        var (coordinator, repository) = Create(new PollData(false, NoValues, null, null, ["Olt.Model: no response (TimeoutException)"], 3));

        var result = await coordinator.RunCycleAsync(CancellationToken.None);

        Assert.Equal(PollOutcome.Unreachable, result.Outcome);
        Assert.Equal(["Ensure", "Sync", "Olt:False", "Log"], repository.Calls);
        Assert.Null(repository.OnuRows);
    }

    [Fact]
    public async Task Failed_scope_is_marked_stale_not_offline()
    {
        var (coordinator, repository) = Create(new PollData(true, NoValues, null, new ScopeResult(false, [], "walk stopped"), ["walk stopped"], 10));

        var result = await coordinator.RunCycleAsync(CancellationToken.None);

        Assert.Equal(PollOutcome.Partial, result.Outcome);
        Assert.Contains("Stale:Onu", repository.Calls);
        Assert.DoesNotContain("Onu", repository.Calls);
    }

    [Fact]
    public async Task Successful_poll_saves_rows_with_alerts_and_derived_pon_counts()
    {
        var onus = new List<RowData> { OnuRow(1, 1, "Online", -18m), OnuRow(1, 2, "Online", -7.73m), OnuRow(1, 3, "Offline", -40m), OnuRow(2, 1, "Online", -20m) };
        var pons = new List<RowData> { new() { IndexKey = "1", PonIndex = 1 }, new() { IndexKey = "2", PonIndex = 2 } };
        var (coordinator, repository) = Create(new PollData(true, NoValues, new ScopeResult(true, pons, null), new ScopeResult(true, onus, null), [], 40));

        var result = await coordinator.RunCycleAsync(CancellationToken.None);

        Assert.Equal(PollOutcome.Success, result.Outcome);
        Assert.Equal(new DateTime(2025, 1, 1, 10, 0, 0, DateTimeKind.Utc), repository.PolledAt); // truncated to seconds
        Assert.Equal(AlertEvaluator.HighRxPower, Assert.Single(repository.OnuRows![1].Alerts).Type);
        Assert.Equal(AlertEvaluator.OnuOffline, Assert.Single(repository.OnuRows![2].Alerts).Type);
        var pon1 = repository.PonRows!.Single(p => p.PonIndex == 1);
        Assert.Equal(3m, pon1.Values["RegisteredOnus"].Number);
        Assert.Equal(2m, pon1.Values["OnlineOnus"].Number);
        Assert.Equal(1m, pon1.Values["OfflineOnus"].Number);
        Assert.Equal("derived", pon1.Values["RegisteredOnus"].Raw);
        Assert.Equal(PollOutcome.Success, repository.Log!.Outcome);
        Assert.Equal(4, repository.Log.OnuCount);
    }

    [Fact]
    public async Task Registration_happens_once()
    {
        var (coordinator, repository) = Create(new PollData(true, NoValues, null, null, [], 1));
        await coordinator.RunCycleAsync(CancellationToken.None);
        await coordinator.RunCycleAsync(CancellationToken.None);
        Assert.Single(repository.Calls, c => c == "Ensure");
    }
}
