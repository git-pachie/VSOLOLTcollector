using System.Net.Sockets;
using Lextm.SharpSnmpLib;
using VSOL.SNMP.Core;
using VSOL.SNMP.Core.Mapping;
using VSOL.SNMP.Infrastructure.Snmp;

namespace VSOL.SNMP.Tests;

/// <summary>Collector against a simulated agent shaped like the V1600GT walk (index 0.pon.onu, header row 1.1.1, IF-MIB).</summary>
public class CollectorTests
{
    private const string Rx = "1.3.6.1.4.1.37950.1.1.6.1.1.3.1.7";
    private const string Sn = "1.3.6.1.4.1.37950.1.1.6.1.1.4.1.5";
    private const string IfOper = "1.3.6.1.2.1.2.2.1.8";
    private const string IfHcIn = "1.3.6.1.2.1.31.1.1.1.6";

    private static FakeTransport Olt() => new(
        ("1.3.6.1.2.1.1.1.0", new OctetString("V1600GT")),
        ("1.3.6.1.4.1.37950.1.1.5.10.12.5.8.0", new OctetString("10 Days 23 Hours 8 Minutes 21 Seconds")),
        ($"{Rx}.0.1.1", new OctetString("-16.16")),
        ($"{Rx}.0.1.2", new OctetString("-7.73")),
        ($"{Rx}.1.1.1", new OctetString("gOnuOpticalInfoRxPwr")), // header row returned by the OLT
        ($"{Sn}.0.1.1", new OctetString("MHEGe971c0e9")),
        ($"{Sn}.0.1.2", new OctetString("HWTC076c09bf")),
        ($"{Sn}.1.1.1", new OctetString("gOnuDetailInfoSn")),
        ($"{SnmpOltCollector.IfNameOid}.3", new OctetString("GE0/3")),
        ($"{SnmpOltCollector.IfNameOid}.5", new OctetString("GPON0/1")),
        ($"{SnmpOltCollector.IfNameOid}.6", new OctetString("GPON0/2")),
        ($"{SnmpOltCollector.IfNameOid}.9", new OctetString("GPON0/1:1")),
        ($"{SnmpOltCollector.IfNameOid}.10", new OctetString("GPON0/1:2")),
        ($"{SnmpOltCollector.IfNameOid}.23", new OctetString("GPON0/2:1")),
        ($"{IfOper}.3", new Integer32(1)),
        ($"{IfOper}.5", new Integer32(1)),
        ($"{IfOper}.6", new Integer32(1)),
        ($"{IfOper}.9", new Integer32(1)),
        ($"{IfOper}.10", new Integer32(1)),
        ($"{IfOper}.23", new Integer32(2)),
        ($"{IfHcIn}.5", new Counter64(326831495582)),
        ($"{IfHcIn}.9", new Counter64(47136166761)));

    private static List<OidMapping> Mappings() =>
    [
        new() { Scope = MappingScope.Olt, Property = "Model", Oid = "1.3.6.1.2.1.1.1.0", Enabled = true },
        new() { Scope = MappingScope.Olt, Property = "DeviceUptimeSeconds", Oid = "1.3.6.1.4.1.37950.1.1.5.10.12.5.8.0", Conversion = ConversionType.DurationText, Enabled = true },
        new() { Scope = MappingScope.Pon, Property = "OperStatus", Oid = IfOper, IndexSource = IndexSource.IfIndex, Conversion = ConversionType.Status, ValueMap = { ["1"] = "Up", ["2"] = "Down" }, Enabled = true },
        new() { Scope = MappingScope.Pon, Property = "InOctets", Oid = IfHcIn, IndexSource = IndexSource.IfIndex, Conversion = ConversionType.Integer, Enabled = true },
        new() { Scope = MappingScope.Onu, Property = "RxPowerDbm", Oid = Rx, Conversion = ConversionType.Scaled, Enabled = true },
        new() { Scope = MappingScope.Onu, Property = "SerialNumber", Oid = Sn, Conversion = ConversionType.GponSerial, Enabled = true },
        new() { Scope = MappingScope.Onu, Property = "Status", Oid = IfOper, IndexSource = IndexSource.IfIndex, Conversion = ConversionType.Status, ValueMap = { ["1"] = "Online", ["2"] = "Offline" }, Enabled = true },
        new() { Scope = MappingScope.Onu, Property = "InOctets", Oid = IfHcIn, IndexSource = IndexSource.IfIndex, Conversion = ConversionType.Integer, Enabled = true },
        new() { Scope = MappingScope.Onu, Property = "DistanceM", Oid = "1.3.6.1.4.1.37950.1.1.6.1.1.4.1.9", Conversion = ConversionType.Integer, Enabled = false }
    ];

    private static readonly WalkSettings Walk = new(Retries: 1, MaxRepetitions: 10, MaxResults: 1000, MaxDuration: TimeSpan.FromMinutes(1));
    private static PollingOptions Polling() => new() { InstanceName = "t", TableIndexPrefix = "0" };

    [Fact]
    public async Task Collects_olt_pon_and_onu_and_merges_table_and_ifmib_rows()
    {
        var data = await new SnmpOltCollector(Olt(), Walk, Mappings(), Polling()).CollectAsync(CancellationToken.None);

        Assert.True(data.OltReachable);
        Assert.Empty(data.Errors);
        Assert.Equal("V1600GT", data.OltValues["Model"].Text);
        Assert.Equal(947301m, data.OltValues["DeviceUptimeSeconds"].Number);

        var pons = data.Pon!.Rows.OrderBy(p => p.PonIndex).ToList();
        Assert.Equal([1, 2], pons.Select(p => p.PonIndex));            // GE0/3 is ignored
        Assert.Equal("Up", pons[0].Values["OperStatus"].Text);
        Assert.Equal(326831495582m, pons[0].Values["InOctets"].Number);

        var onus = data.Onu!.Rows.OrderBy(o => o.PonIndex).ThenBy(o => o.OnuIndex).ToList();
        Assert.Equal(["1.1", "1.2", "2.1"], onus.Select(o => o.IndexKey));   // header row 1.1.1 dropped
        Assert.Equal("MHEGE971C0E9", onus[0].SerialNumber);
        Assert.Equal(-16.16m, onus[0].Values["RxPowerDbm"].Number);
        Assert.Equal("Online", onus[0].Values["Status"].Text);              // from IF-MIB, merged into the table row
        Assert.Equal(47136166761m, onus[0].Values["InOctets"].Number);
        Assert.Equal("Offline", onus[2].Values["Status"].Text);              // ONU only in IF-MIB
        Assert.Null(onus[2].SerialNumber);
        Assert.DoesNotContain(onus, o => o.Values.ContainsKey("DistanceM")); // disabled mapping not polled
    }

    [Fact]
    public async Task Unreachable_olt_skips_walks()
    {
        var agent = Olt();
        agent.BeforeGetBulk = _ => throw new InvalidOperationException("walk must not run");
        var unreachable = new UnreachableTransport();

        var data = await new SnmpOltCollector(unreachable, Walk, Mappings(), Polling()).CollectAsync(CancellationToken.None);

        Assert.False(data.OltReachable);
        Assert.Null(data.Onu);
        Assert.Equal(2, data.Requests); // first scalar: 1 try + 1 retry, then stop
        Assert.Single(data.Errors);
    }

    [Fact]
    public async Task Incomplete_walk_fails_only_that_scope()
    {
        var agent = Olt();
        agent.Override = start => start.ToString().StartsWith(Rx) ? throw new SocketException() : null;

        var data = await new SnmpOltCollector(agent, Walk, Mappings(), Polling()).CollectAsync(CancellationToken.None);

        Assert.True(data.OltReachable);
        Assert.True(data.Pon!.Success);
        Assert.False(data.Onu!.Success);
        Assert.Contains(data.Errors, e => e.Contains("Onu.RxPowerDbm walk stopped"));
    }

    /// <summary>
    /// The V1600GT lists only one PON's ONUs in table walks; PON 2 rows answer direct GETs only.
    /// Get mode must find them through the IF-MIB ONU list.
    /// </summary>
    private static FakeTransport OltHidingPon2()
    {
        var agent = new FakeTransport(
            ("1.3.6.1.2.1.1.1.0", new OctetString("V1600GT")),
            ($"{Rx}.0.1.1", new OctetString("-16.16")),
            ($"{Rx}.0.2.1", new OctetString("-4.11")),
            ($"{Rx}.0.2.2", new OctetString("0.00")),
            ($"{Rx}.1.1.1", new OctetString("gOnuOpticalInfoRxPwr")),
            ($"{Sn}.0.1.1", new OctetString("MHEGe971c0e9")),
            ($"{Sn}.0.2.1", new OctetString("YHTCba1f54b0")),
            ($"{Sn}.0.2.2", new OctetString("")),
            ($"{Auth}.0.2.2", new OctetString("GZTZ42c2f751")),
            ($"{SnmpOltCollector.IfNameOid}.9", new OctetString("GPON0/1:1")),
            ($"{SnmpOltCollector.IfNameOid}.23", new OctetString("GPON0/2:1")),
            ($"{SnmpOltCollector.IfNameOid}.24", new OctetString("GPON0/2:2")),
            ($"{IfOper}.9", new Integer32(1)),
            ($"{IfOper}.23", new Integer32(1)),
            ($"{IfOper}.24", new Integer32(2)));
        agent.HiddenFromWalk.Add(".0.2.");
        return agent;
    }

    private const string Auth = "1.3.6.1.4.1.37950.1.1.6.1.1.2.1.5";

    private static List<OidMapping> OnuMappings() =>
    [
        new() { Scope = MappingScope.Olt, Property = "Model", Oid = "1.3.6.1.2.1.1.1.0", Enabled = true },
        new() { Scope = MappingScope.Onu, Property = "RxPowerDbm", Oid = Rx, Conversion = ConversionType.Scaled, Enabled = true },
        new() { Scope = MappingScope.Onu, Property = "SerialNumber", Oid = Sn, Conversion = ConversionType.GponSerial, Enabled = true },
        new() { Scope = MappingScope.Onu, Property = "AuthInfo", Oid = Auth, Conversion = ConversionType.Text, Enabled = true },
        new() { Scope = MappingScope.Onu, Property = "Status", Oid = IfOper, IndexSource = IndexSource.IfIndex, Conversion = ConversionType.Status, ValueMap = { ["1"] = "Online", ["2"] = "Offline" }, Enabled = true }
    ];

    [Fact]
    public async Task Walk_mode_misses_onus_the_olt_hides_from_walks()
    {
        var data = await new SnmpOltCollector(OltHidingPon2(), Walk, OnuMappings(), Polling()).CollectAsync(CancellationToken.None);
        var pon2 = data.Onu!.Rows.Single(r => r.IndexKey == "2.1");
        Assert.Null(pon2.SerialNumber); // the problem seen on the real OLT
    }

    [Fact]
    public async Task Get_mode_reads_every_onu_listed_in_ifmib_with_one_request_per_onu()
    {
        var agent = OltHidingPon2();
        var polling = Polling();
        polling.OnuTableAccess = OnuTableAccess.Get;

        var data = await new SnmpOltCollector(agent, Walk, OnuMappings(), polling).CollectAsync(CancellationToken.None);

        Assert.True(data.Onu!.Success);
        var rows = data.Onu.Rows.OrderBy(r => r.PonIndex).ThenBy(r => r.OnuIndex).ToList();
        Assert.Equal(["1.1", "2.1", "2.2"], rows.Select(r => r.IndexKey)); // header row 1.1.1 is never requested
        Assert.Equal("YHTCBA1F54B0", rows[1].SerialNumber);
        Assert.Equal(-4.11m, rows[1].Values["RxPowerDbm"].Number);
        Assert.Equal("Online", rows[1].Values["Status"].Text);
        Assert.Null(rows[2].SerialNumber);                       // detail serial empty for the offline ONU
        Assert.Equal("GZTZ42c2f751", rows[2].Values["AuthInfo"].Text); // fallback applied later by OnuRules
        Assert.Equal(1 + 3, agent.GetRequests);                  // 1 OLT scalar + 1 GET per ONU
    }

    [Fact]
    public async Task Get_mode_skips_an_undecodable_value_and_keeps_the_rest()
    {
        var agent = OltHidingPon2();
        agent.Undecodable.Add($"{Rx}.0.2.1");
        var polling = Polling();
        polling.OnuTableAccess = OnuTableAccess.Get;

        var data = await new SnmpOltCollector(agent, Walk, OnuMappings(), polling).CollectAsync(CancellationToken.None);

        var row = data.Onu!.Rows.Single(r => r.IndexKey == "2.1");
        Assert.True(data.Onu.Success);
        Assert.False(row.Values.ContainsKey("RxPowerDbm"));
        Assert.Equal("YHTCBA1F54B0", row.SerialNumber);
        Assert.Contains(data.Errors, e => e.Contains("Onu.RxPowerDbm 2/1"));
    }

    /// <summary>V1600GS shape: ONU tables indexed pon.onu (no leading 0), ONU ifName "GPON01ONU&lt;n&gt; &lt;name&gt;".</summary>
    private static FakeTransport V1600GS() => new(
        ("1.3.6.1.2.1.1.1.0", new OctetString("V1600GS")),
        ($"{Rx}.1.1", new OctetString("-20.65")),
        ($"{Rx}.1.2", new OctetString("-27.45")),
        ($"{Sn}.1.1", new OctetString("ZICG12345678")),
        ($"{Sn}.1.2", new OctetString("HWTC076c09bf")),
        ($"{SnmpOltCollector.IfNameOid}.1", new OctetString("GE0/1")),
        ($"{SnmpOltCollector.IfNameOid}.4", new OctetString("GPON0/1")),
        ($"{SnmpOltCollector.IfNameOid}.7", new OctetString("GPON01ONU1 G_area_customer")),
        ($"{SnmpOltCollector.IfNameOid}.8", new OctetString("GPON01ONU2 G_area_other")),
        ($"{IfOper}.4", new Integer32(1)),
        ($"{IfOper}.7", new Integer32(1)),
        ($"{IfOper}.8", new Integer32(2)));

    private static PollingOptions AutoGet() => new() { InstanceName = "t", OnuTableAccess = OnuTableAccess.Get }; // defaults: auto prefix, both name styles

    [Fact]
    public async Task Auto_prefix_reads_a_V1600GS_with_pon_onu_index_and_its_interface_names()
    {
        var agent = V1600GS();
        var collector = new SnmpOltCollector(agent, Walk, OnuMappings(), AutoGet());

        var data = await collector.CollectAsync(CancellationToken.None);

        Assert.True(data.Onu!.Success);
        var rows = data.Onu.Rows.OrderBy(r => r.OnuIndex).ToList();
        Assert.Equal(["1.1", "1.2"], rows.Select(r => r.IndexKey));
        Assert.Equal("ZICG12345678", rows[0].SerialNumber);
        Assert.Equal(-27.45m, rows[1].Values["RxPowerDbm"].Number);
        Assert.Equal("Offline", rows[1].Values["Status"].Text);
        Assert.Equal(1 + 1 + 2, agent.GetRequests); // OLT scalar + one detection GET + one GET per ONU

        var before = agent.GetRequests;
        await collector.CollectAsync(CancellationToken.None);
        Assert.Equal(1 + 2, agent.GetRequests - before); // detection is not repeated on the next poll
    }

    [Fact]
    public async Task Auto_prefix_reads_a_V1600GT_with_0_pon_onu_index()
    {
        var agent = OltHidingPon2();
        var data = await new SnmpOltCollector(agent, Walk, OnuMappings(), AutoGet()).CollectAsync(CancellationToken.None);

        var rows = data.Onu!.Rows.OrderBy(r => r.PonIndex).ThenBy(r => r.OnuIndex).ToList();
        Assert.Equal(["1.1", "2.1", "2.2"], rows.Select(r => r.IndexKey));
        Assert.Equal("YHTCBA1F54B0", rows[1].SerialNumber);
        Assert.Equal(-4.11m, rows[1].Values["RxPowerDbm"].Number);
    }

    [Fact]
    public async Task Auto_prefix_in_walk_mode_accepts_both_styles_and_drops_the_V1600GT_header_row()
    {
        var gt = await new SnmpOltCollector(Olt(), Walk, Mappings(), new PollingOptions { InstanceName = "t" }).CollectAsync(CancellationToken.None);
        Assert.Equal(["1.1", "1.2", "2.1"], gt.Onu!.Rows.Select(o => o.IndexKey).OrderBy(k => k));
        Assert.Equal("MHEGE971C0E9", gt.Onu.Rows.Single(o => o.IndexKey == "1.1").SerialNumber);

        var gs = await new SnmpOltCollector(V1600GS(), Walk, OnuMappings(), new PollingOptions { InstanceName = "t" }).CollectAsync(CancellationToken.None);
        Assert.Equal(["1.1", "1.2"], gs.Onu!.Rows.Select(o => o.IndexKey).OrderBy(k => k));
        Assert.Equal(-20.65m, gs.Onu.Rows.Single(o => o.IndexKey == "1.1").Values["RxPowerDbm"].Number);
    }

    [Fact]
    public void TableIndexPrefix_accepts_auto()
    {
        Assert.Empty(new PollingOptions { InstanceName = "t", TableIndexPrefix = "auto" }.Validate());
        Assert.Empty(new PollingOptions { InstanceName = "t", TableIndexPrefix = "0" }.Validate());
        Assert.NotEmpty(new PollingOptions { InstanceName = "t", TableIndexPrefix = "x" }.Validate());
    }

    private sealed class UnreachableTransport : ISnmpTransport
    {
        public IList<Variable> GetMany(IList<ObjectIdentifier> oids) => throw new SocketException();
        public IList<Variable> Get(ObjectIdentifier oid) => throw new SocketException();
        public IList<Variable> GetBulk(ObjectIdentifier start, int maxRepetitions) => throw new SocketException();
    }
}
