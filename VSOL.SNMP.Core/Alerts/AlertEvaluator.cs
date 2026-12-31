using System.Globalization;
using VSOL.SNMP.Core.Polling;

namespace VSOL.SNMP.Core.Alerts;

/// <summary>
/// State-based alerts: an alert is active while its condition holds in the latest successful poll.
/// The database raises new alerts and clears ones whose condition no longer holds. ONUs missing from a poll
/// (stale) keep their alerts unchanged, because their state is unknown.
/// </summary>
public static class AlertEvaluator
{
    public const string OnuOffline = "OnuOffline";
    public const string LowRxPower = "LowRxPower";
    public const string HighRxPower = "HighRxPower";
    /// <summary>Raised by the database (usp_SnmpSaveOltPoll) when the OLT stops answering; notification only.</summary>
    public const string OltUnreachable = "OltUnreachable";

    public static IReadOnlyList<AlertData> Evaluate(RowData onu, AlertOptions options)
    {
        var alerts = new List<AlertData>();
        if (!options.Enabled) return alerts;

        if (onu.Values.TryGetValue("Status", out var status) && string.Equals(status.Text, "Offline", StringComparison.OrdinalIgnoreCase))
            alerts.Add(new AlertData(OnuOffline, "Warning", "OLT reports the ONU offline."));

        // Rx power is only meaningful while the ONU is online.
        var online = status is null || !string.Equals(status.Text, "Offline", StringComparison.OrdinalIgnoreCase);
        if (online && onu.Values.TryGetValue("RxPowerDbm", out var rx) && rx.Number is { } dbm)
        {
            var text = dbm.ToString("0.00", CultureInfo.InvariantCulture);
            if (options.LowRxPowerDbm is { } low && dbm < low)
                alerts.Add(new AlertData(LowRxPower, "Warning", $"ONU Rx power {text} dBm is below {low.ToString(CultureInfo.InvariantCulture)} dBm."));
            if (options.HighRxPowerDbm is { } high && dbm > high)
                alerts.Add(new AlertData(HighRxPower, "Warning", $"ONU Rx power {text} dBm is above {high.ToString(CultureInfo.InvariantCulture)} dBm."));
        }
        return alerts;
    }
}
