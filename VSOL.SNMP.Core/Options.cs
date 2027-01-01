namespace VSOL.SNMP.Core;

public enum OnuIndexMode
{
    /// <summary>The last two index arcs are PON index and ONU index, for example column.1.5.</summary>
    PonOnu,
    /// <summary>One opaque index arc used as OnuIndex; PonIndex and OnuIndex can come from mapped columns.</summary>
    Composite
}

public enum OnuTableAccess
{
    /// <summary>Walk each ONU table column with GETBULK.</summary>
    Walk,
    /// <summary>
    /// GET each ONU's columns by index, using the ONU list from IF-MIB ifName. Needed on the V1600GT, whose agent
    /// lists only one PON's ONUs in table walks but answers direct GETs for every PON.
    /// </summary>
    Get
}

public sealed class PollingOptions
{
    public const string Section = "Polling";

    /// <summary>Unique name for this collector instance; one instance polls one OLT.</summary>
    public string InstanceName { get; set; } = "";
    public int IntervalSeconds { get; set; } = 300;
    public OnuIndexMode OnuIndexMode { get; set; } = OnuIndexMode.PonOnu;
    public OnuTableAccess OnuTableAccess { get; set; } = OnuTableAccess.Walk;

    /// <summary>
    /// Leading index arcs that table rows must start with; they are removed before decoding PON/ONU.
    /// The V1600GT uses index 0.pon.onu (and returns a column-name row at 1.1.1); the V1600GS uses pon.onu.
    /// "auto" (default) detects the style from the OLT; "0" or "" force one.
    /// </summary>
    public string TableIndexPrefix { get; set; } = "auto";

    public static bool IsAutoPrefix(string? prefix) => string.Equals(prefix, "auto", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Regex applied to IF-MIB ifName for IfIndex mappings. Group "pon" is required; group "onu" marks an ONU interface.
    /// V1600GT names: "GPON0/1" (PON port) and "GPON0/1:7" (ONU 7 on PON 1).
    /// V1600GS names: "GPON0/1" (PON port) and "GPON01ONU7 &lt;ONU name&gt;" (ONU 7 on PON 1).
    /// </summary>
    public string IfNamePattern { get; set; } = @"^GPON(?:\d+/(?<pon>\d+)(?::(?<onu>\d+))?|\d(?<pon>\d+)ONU(?<onu>\d+)(?:\s.*)?)$";

    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(InstanceName) || InstanceName.Length > 100) errors.Add("Polling:InstanceName is required (max 100 characters).");
        if (IntervalSeconds is < 30 or > 86400) errors.Add("Polling:IntervalSeconds must be 30-86400.");
        if (TableIndexPrefix.Length > 0 && !IsAutoPrefix(TableIndexPrefix) && !System.Text.RegularExpressions.Regex.IsMatch(TableIndexPrefix, @"^\d+(\.\d+)*$"))
            errors.Add("Polling:TableIndexPrefix must be \"auto\", empty or dotted numbers, for example \"0\".");
        try
        {
            var regex = new System.Text.RegularExpressions.Regex(IfNamePattern);
            if (!regex.GetGroupNames().Contains("pon")) errors.Add("Polling:IfNamePattern needs a named group \"pon\".");
        }
        catch (ArgumentException) { errors.Add("Polling:IfNamePattern is not a valid regular expression."); }
        if (OnuTableAccess == OnuTableAccess.Get && OnuIndexMode != OnuIndexMode.PonOnu)
            errors.Add("Polling:OnuTableAccess Get requires OnuIndexMode PonOnu.");
        return errors;
    }
}

public sealed class RetentionOptions
{
    public const string Section = "Retention";

    public bool Enabled { get; set; } = true;
    public int HistoryDays { get; set; } = 90;
    public int BatchSize { get; set; } = 5000;
    public int RunIntervalHours { get; set; } = 24;

    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();
        if (HistoryDays is < 1 or > 3650) errors.Add("Retention:HistoryDays must be 1-3650.");
        if (BatchSize is < 100 or > 100_000) errors.Add("Retention:BatchSize must be 100-100000.");
        if (RunIntervalHours is < 1 or > 168) errors.Add("Retention:RunIntervalHours must be 1-168.");
        return errors;
    }
}

public sealed class AlertOptions
{
    public const string Section = "Alerts";

    public bool Enabled { get; set; } = true;
    /// <summary>ONU Rx power below this raises LowRxPower. Default -27 dBm suits GPON class B+ optics.</summary>
    public decimal? LowRxPowerDbm { get; set; } = -27m;
    /// <summary>ONU Rx power above this raises HighRxPower (receiver overload).</summary>
    public decimal? HighRxPowerDbm { get; set; } = -8m;
}
