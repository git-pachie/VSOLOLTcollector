using Lextm.SharpSnmpLib;
using VSOL.SNMP.Discovery.Results;

namespace VSOL.SNMP.Tests;

public class ResultsTests
{
    private static readonly DateTime At = new(2025, 1, 2, 3, 4, 5, DateTimeKind.Utc);

    private static OidRecord Record(string oid, string value, string hex = "") =>
        new(oid, "OctetString", value, hex, "Test", "192.168.111.201", At);

    [Theory]
    [InlineData("plain", "plain")]
    [InlineData("a,b", "\"a,b\"")]
    [InlineData("say \"hi\"", "\"say \"\"hi\"\"\"")]
    [InlineData("line1\nline2", "\"line1\nline2\"")]
    [InlineData(" padded ", "\" padded \"")]
    [InlineData("", "")]
    public void Escape_follows_rfc4180(string input, string expected) =>
        Assert.Equal(expected, CsvExporter.Escape(input));

    [Fact]
    public void Csv_has_required_header_and_round_trips_values()
    {
        var path = Path.Combine(Path.GetTempPath(), $"vsol-test-{Guid.NewGuid():N}.csv");
        try
        {
            CsvExporter.Write(path, [Record("1.3.6.1.4.1.37950.1.2.3.4.5", "a,\"b\"")]);
            var lines = File.ReadAllLines(path);

            Assert.Equal("OID,DataType,RawValue,RawHex,WalkCategory,SourceIP,CollectedAtUtc", lines[0]);
            Assert.Equal("1.3.6.1.4.1.37950.1.2.3.4.5,OctetString,\"a,\"\"b\"\"\",,Test,192.168.111.201,2025-01-02T03:04:05.0000000Z", lines[1]);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void BuildPath_uses_timestamped_safe_file_name()
    {
        var folder = Path.Combine(Path.GetTempPath(), $"vsol-test-{Guid.NewGuid():N}");
        try
        {
            var name = Path.GetFileName(CsvExporter.BuildPath(folder, "Walk-Vsol Enterprise"));
            Assert.Matches(@"^Walk-Vsol_Enterprise-\d{8}-\d{9}\.csv$", name);
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
    }

    [Fact]
    public void Formatter_gives_text_and_hex_for_readable_strings_and_trims_trailing_nuls()
    {
        var (raw, hex) = ValueFormatter.Format(new OctetString([0x56, 0x31, 0x00]));
        Assert.Equal("V1", raw);
        Assert.Equal("56 31 00", hex);
    }

    [Fact]
    public void Formatter_masks_binary_strings_and_keeps_exact_hex()
    {
        // A MAC address is binary; hex keeps it exactly.
        var (raw, hex) = ValueFormatter.Format(new OctetString([0x00, 0x1A, 0x2B, 0x41, 0xFF, 0x01]));
        Assert.Equal("00 1A 2B 41 FF 01", hex);
        Assert.Equal("..+A..", raw);
    }

    [Fact]
    public void Formatter_gives_raw_timeticks_count()
    {
        var (raw, hex) = ValueFormatter.Format(new TimeTicks(3_590_000_000));
        Assert.Equal("3590000000", raw);
        Assert.Equal("", hex);
    }

    [Fact]
    public void Formatter_keeps_signed_integers()
    {
        Assert.Equal("-2512", ValueFormatter.Format(new Integer32(-2512)).RawValue);
    }

    [Fact]
    public void Search_by_oid_prefix_matches_whole_arcs_only()
    {
        var records = new[] { Record("1.3.6.1.2.1.1.5.0", "x"), Record("1.3.6.1.2.1.11.1.0", "y"), Record("1.3.6.1.2.1.1", "z") };

        var found = OidSearch.Find(records, ".1.3.6.1.2.1.1").Select(r => r.Oid).ToArray();

        Assert.Equal(["1.3.6.1.2.1.1.5.0", "1.3.6.1.2.1.1"], found);
    }

    [Fact]
    public void Search_by_text_is_case_insensitive_across_value_and_hex()
    {
        var records = new[] { Record("1.1", "gpon-olt_2GPON"), Record("1.2", "...", "00 1A 2B"), Record("1.3", "other") };

        Assert.Equal(["1.1"], OidSearch.Find(records, "GPON-OLT").Select(r => r.Oid));
        Assert.Equal(["1.2"], OidSearch.Find(records, "1a 2b").Select(r => r.Oid));
    }

    [Fact]
    public void Search_with_plain_number_matches_values_not_oid_subtree()
    {
        var records = new[] { Record("1.3.6.1.9", "1490"), Record("1490.1", "x") };

        Assert.Equal(2, OidSearch.Find(records, "1490").Count());
    }
}
