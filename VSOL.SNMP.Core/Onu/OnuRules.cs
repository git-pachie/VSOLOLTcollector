using System.Text.RegularExpressions;
using VSOL.SNMP.Core.Conversion;
using VSOL.SNMP.Core.Polling;

namespace VSOL.SNMP.Core.Onu;

/// <summary>Rules applied to each collected ONU row before it is stored.</summary>
public static partial class OnuRules
{
    public const string AuthInfo = "AuthInfo";
    public const string AuthMode = "AuthMode";

    /// <summary>Readings an offline ONU cannot provide; the OLT reports placeholders such as "0.00".</summary>
    private static readonly string[] OfflinePlaceholders =
        ["RxPowerDbm", "TxPowerDbm", "OltRxPowerDbm", "TemperatureC", "VoltageV", "BiasCurrentMa", "DistanceM"];

    [GeneratedRegex("^[A-Z]{4}[0-9A-F]{8}$")]
    private static partial Regex GponSerial();

    public static void Apply(RowData row)
    {
        ResolveSerial(row);
        ClearOfflineReadings(row);
    }

    /// <summary>
    /// When the detail table has no serial (offline ONUs), use the registered authentication info, but only when
    /// it is a GPON serial (4 letters + 8 hex) and the auth mode, if mapped, is SN. Auth info is never stored,
    /// because in LOID/password modes it is not a serial.
    /// </summary>
    public static void ResolveSerial(RowData row)
    {
        if (row.SerialNumber is null
            && row.Values.TryGetValue(AuthInfo, out var auth)
            && (!row.Values.TryGetValue(AuthMode, out var mode) || string.Equals(mode.Text, "SN", StringComparison.OrdinalIgnoreCase)))
        {
            var serial = SerialNormalizer.Normalize(auth.Text);
            if (serial is not null && GponSerial().IsMatch(serial)) row.SerialNumber = serial;
        }
        row.Values.Remove(AuthInfo);
        row.Values.Remove(AuthMode);
    }

    /// <summary>When the OLT reports the ONU offline, optical readings are unavailable (NULL); raw values are kept.</summary>
    public static void ClearOfflineReadings(RowData row)
    {
        if (!row.Values.TryGetValue("Status", out var status) || !string.Equals(status.Text, "Offline", StringComparison.OrdinalIgnoreCase))
            return;
        foreach (var property in OfflinePlaceholders)
            if (row.Values.TryGetValue(property, out var value) && value.IsAvailable)
                row.Values[property] = new ConvertedValue(value.Raw, null);
    }
}
