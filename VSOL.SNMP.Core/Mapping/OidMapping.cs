namespace VSOL.SNMP.Core.Mapping;

public enum MappingScope { Olt, Pon, Onu }

public enum ConversionType
{
    /// <summary>Text as returned, trimmed.</summary>
    Text,
    /// <summary>Whole number (Integer32, Gauge32, Counter, TimeTicks or numeric text).</summary>
    Integer,
    /// <summary>value * Scale + Offset.</summary>
    Scaled,
    /// <summary>dBm = 10 * log10(value * Scale) + Offset, where value * Scale is in milliwatts.</summary>
    Log10Milliwatt,
    /// <summary>Raw value looked up in ValueMap; unmapped values become "Unknown".</summary>
    Status,
    /// <summary>Bytes as hex.</summary>
    Hex,
    /// <summary>6 bytes or MAC text formatted as AA:BB:CC:DD:EE:FF.</summary>
    MacAddress,
    /// <summary>GPON serial normalised to vendor + 8 hex digits (for example VSOL1234ABCD).</summary>
    GponSerial,
    /// <summary>Duration text to seconds: "10 Days 23 Hours 8 Minutes 21 Seconds", "8 03:31:29" or "03:03:59".</summary>
    DurationText
}

/// <summary>How a table column's instance index identifies the PON port or ONU.</summary>
public enum IndexSource
{
    /// <summary>The index after the column OID is the PON (and ONU) number, after removing Polling:TableIndexPrefix.</summary>
    Table,
    /// <summary>The index is an IF-MIB ifIndex, resolved to PON/ONU through ifName and Polling:IfNamePattern.</summary>
    IfIndex
}

/// <summary>
/// Maps one device OID to one stored property. For Pon and Onu scope the OID is a table column and the
/// instance index after it identifies the row. Only mappings with Enabled = true are polled.
/// </summary>
public sealed class OidMapping
{
    public string Property { get; set; } = "";
    public MappingScope Scope { get; set; }
    public string Oid { get; set; } = "";
    public ConversionType Conversion { get; set; } = ConversionType.Text;
    public IndexSource IndexSource { get; set; } = IndexSource.Table;
    public decimal Scale { get; set; } = 1;
    public decimal Offset { get; set; }
    public string? Unit { get; set; }
    /// <summary>Raw values meaning "not available" (for example "-40.00" or "65535"); stored as NULL.</summary>
    public List<string> InvalidValues { get; set; } = [];
    /// <summary>For Status conversion: raw value to stored text, for example "1" to "Online".</summary>
    public Dictionary<string, string> ValueMap { get; set; } = [];
    public string ValidationStatus { get; set; } = "Candidate";
    public bool Enabled { get; set; }
    public string? Notes { get; set; }
}
