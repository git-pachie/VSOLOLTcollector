using System.Text.RegularExpressions;
using VSOL.SNMP.Core;

namespace VSOL.SNMP.Tests;

/// <summary>The default Polling:IfNamePattern must read PON and ONU numbers from both V1600GT and V1600GS ifName values.</summary>
public class IfNamePatternTests
{
    private static readonly Regex Pattern = new(new PollingOptions().IfNamePattern);

    [Theory]
    [InlineData("GPON0/1", 1, null)]                  // PON port, both models
    [InlineData("GPON0/2", 2, null)]
    [InlineData("GPON0/1:7", 1, 7)]                   // V1600GT ONU
    [InlineData("GPON0/2:12", 2, 12)]
    [InlineData("GPON01ONU9 G_area_customer", 1, 9)]  // V1600GS ONU with its name
    [InlineData("GPON01ONU28", 1, 28)]
    [InlineData("GPON010ONU3 name with spaces", 10, 3)]
    public void Reads_pon_and_onu(string ifName, int pon, int? onu)
    {
        var match = Pattern.Match(ifName);
        Assert.True(match.Success);
        Assert.Equal(pon, int.Parse(match.Groups["pon"].Value));
        Assert.Equal(onu, match.Groups["onu"].Success ? int.Parse(match.Groups["onu"].Value) : null);
    }

    [Theory]
    [InlineData("GE0/1")]
    [InlineData("VLAN1")]
    [InlineData("GPON01ONUx")]
    [InlineData("EPON0/1:1")]
    public void Ignores_other_interfaces(string ifName) => Assert.DoesNotMatch(Pattern, ifName);

    [Fact]
    public void Default_pattern_passes_validation() => Assert.Empty(new PollingOptions { InstanceName = "x" }.Validate());
}
