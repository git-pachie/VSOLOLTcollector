using Microsoft.Extensions.Configuration;
using VSOL.SNMP.Core;
using VSOL.SNMP.Worker;

namespace VSOL.SNMP.Tests;

/// <summary>"SNMPDevices": several OLTs in one service; community from the shared Snmp:Community or per device.</summary>
public class DeviceConfigurationTests
{
    private static IConfiguration Config(params (string Key, string? Value)[] values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values.Select(v => new KeyValuePair<string, string?>(v.Key, v.Value))).Build();

    private static (string, string?)[] TwoOlts() =>
    [
        ("Snmp:Community", "shared-community"),
        ("SNMPDevices:0:Identifier", "OLT1"),
        ("SNMPDevices:0:TargetIp", "192.0.2.1"),
        ("SNMPDevices:0:InstanceName", "olt-1"),
        ("SNMPDevices:1:Identifer", "OLT2"),          // spelling variant is accepted
        ("SNMPDevices:1:TargetIp", "192.0.2.2"),
        ("SNMPDevices:1:InstanceName", "olt-2"),
        ("SNMPDevices:1:PollingIntervalSeconds", "600"),
        ("SNMPDevices:1:PollingTableIndexPrefix", "auto")
    ];

    [Fact]
    public void Reads_every_device_with_shared_community_and_defaults()
    {
        var (devices, errors) = DeviceConfiguration.Load(Config(TwoOlts()));

        Assert.Empty(errors);
        Assert.Equal(["OLT1", "OLT2"], devices.Select(d => d.Name));
        Assert.All(devices, d => Assert.Equal("shared-community", d.Snmp.Community));
        Assert.Equal("192.0.2.2", devices[1].Snmp.TargetIp);
        Assert.Equal(600, devices[1].Polling.IntervalSeconds);
        Assert.Equal(300, devices[0].Polling.IntervalSeconds);
        Assert.Equal(OnuTableAccess.Get, devices[0].Polling.OnuTableAccess);
        Assert.Equal(new PollingOptions().IfNamePattern, devices[0].Polling.IfNamePattern);
        Assert.Equal(5000, devices[0].Snmp.TimeoutMs);
    }

    [Fact]
    public void Device_community_overrides_the_shared_one_even_from_another_file()
    {
        // appsettings.json lists the devices; appsettings.Production.json adds a community at the same position.
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(TwoOlts().Select(v => new KeyValuePair<string, string?>(v.Item1, v.Item2)))
            .AddInMemoryCollection([new("SNMPDevices:1:CommunityName", "olt2-community")])
            .Build();

        var (devices, errors) = DeviceConfiguration.Load(configuration);

        Assert.Empty(errors);
        Assert.Equal("shared-community", devices[0].Snmp.Community);
        Assert.Equal("olt2-community", devices[1].Snmp.Community);
        Assert.Equal("SNMPDevices:1:CommunityName", devices[1].CommunityKey);
    }

    [Fact]
    public void Reports_duplicates_missing_community_and_bad_values_per_device()
    {
        var (_, errors) = DeviceConfiguration.Load(Config(
            ("SNMPDevices:0:Identifier", "OLT1"), ("SNMPDevices:0:TargetIp", "192.0.2.1"), ("SNMPDevices:0:InstanceName", "same"),
            ("SNMPDevices:1:Identifier", "OLT1"), ("SNMPDevices:1:TargetIp", "not-an-ip"), ("SNMPDevices:1:InstanceName", "same")));

        Assert.Contains(errors, e => e.StartsWith("OLT1:") && e.Contains("Community is not set"));
        Assert.Contains(errors, e => e.Contains("TargetIp must be an IP address"));
        Assert.Contains(errors, e => e.Contains("Identifier \"OLT1\" is used by more than one device"));
        Assert.Contains(errors, e => e.Contains("InstanceName \"same\" is used by more than one device"));
    }

    [Fact]
    public void Disabled_devices_are_skipped_and_at_least_one_is_required()
    {
        var values = TwoOlts().Append(("SNMPDevices:1:Enabled", "false")).ToArray();
        var (devices, errors) = DeviceConfiguration.Load(Config(values));
        Assert.Empty(errors);
        Assert.Equal(["OLT1"], devices.Select(d => d.Name));

        var (_, none) = DeviceConfiguration.Load(Config(("SNMPDevices:0:Enabled", "false"), ("SNMPDevices:0:TargetIp", "192.0.2.1")));
        Assert.Contains(none, e => e.Contains("no enabled device"));
    }

    [Fact]
    public void Without_SNMPDevices_the_single_Snmp_and_Polling_sections_still_work()
    {
        var (devices, errors) = DeviceConfiguration.Load(Config(
            ("Snmp:TargetIp", "192.0.2.9"), ("Snmp:Community", "c"), ("Polling:InstanceName", "legacy-olt")));

        Assert.Empty(errors);
        var device = Assert.Single(devices);
        Assert.Equal("legacy-olt", device.Polling.InstanceName);
        Assert.Equal("192.0.2.9", device.Snmp.TargetIp);
    }

    [Fact]
    public void Placeholder_in_a_device_community_is_reported_by_device_name()
    {
        var configuration = Config(TwoOlts().Select(v => v.Item1 == "Snmp:Community" ? (v.Item1, "<SNMP read-only community>") : v)
            .Append(("ConnectionStrings:SnmpDb", "Server=x;Database=y")).ToArray());
        var (devices, _) = DeviceConfiguration.Load(configuration);

        var problems = PlaceholderCheck.Find(configuration, devices, emailInUse: false);

        Assert.Equal(2, problems.Count);
        Assert.Contains(problems, p => p.StartsWith("OLT1: community (Snmp:Community)"));
        Assert.DoesNotContain(problems, p => p.Contains("shared-community"));
    }
}
