using System.Globalization;
using System.Net;
using System.Text;
using VSOL.SNMP.Core.Alerts;

namespace VSOL.SNMP.Core.Notifications;

/// <summary>Builds one summary e-mail (plain text and HTML) for a batch of alert events.</summary>
public static class NotificationComposer
{
    public static EmailMessage Compose(string subjectPrefix, string instanceName, string managementIp,
        IReadOnlyList<PendingNotification> items, TimeZoneInfo zone)
    {
        var subject = SingleLine($"{subjectPrefix} {instanceName}: {Summary(items)}".Trim());
        var zoneLabel = ZoneLabel(zone, items.Count > 0 ? items[0].OccurredAtUtc : DateTime.UtcNow);

        var text = new StringBuilder();
        text.AppendLine($"VSOL OLT {instanceName} ({managementIp})");
        text.AppendLine($"Times are {zoneLabel}.");
        text.AppendLine();
        foreach (var item in items)
        {
            text.AppendLine($"{(item.IsRaised ? "NEW    " : "CLEARED")}  {Time(item.OccurredAtUtc, zone)}  {item.AlertType}  {Target(item)}");
            text.AppendLine($"         {item.Message}");
            if (Now(item) is { } now) text.AppendLine($"         Now: {now}");
        }

        var html = new StringBuilder();
        html.Append("<html><body style=\"font-family:Segoe UI,Arial,sans-serif;font-size:13px\">");
        html.Append($"<p><b>VSOL OLT {E(instanceName)}</b> ({E(managementIp)})<br>{E(Summary(items))}</p>");
        html.Append("<table cellpadding=\"5\" cellspacing=\"0\" style=\"border-collapse:collapse;border:1px solid #ccc\">");
        html.Append("<tr style=\"background:#eef2f7\">");
        foreach (var header in new[] { "Event", $"Time ({zoneLabel})", "Alert", "ONU", "Serial", "Name", "Details", "Now" })
            html.Append($"<th style=\"border:1px solid #ccc;text-align:left\">{E(header)}</th>");
        html.Append("</tr>");
        foreach (var item in items)
        {
            var color = item.IsRaised ? "#b00020" : "#1b7f3a";
            html.Append("<tr>");
            Cell($"<b style=\"color:{color}\">{(item.IsRaised ? "NEW" : "CLEARED")}</b>");
            Cell(E(Time(item.OccurredAtUtc, zone)));
            Cell(E(item.AlertType));
            Cell(E(item.IsOnu ? $"{item.PonIndex}/{item.OnuIndex}" : "OLT"));
            Cell(E(item.SerialNumber ?? ""));
            Cell(E(item.OnuName ?? ""));
            Cell(E(item.Message));
            Cell(E(Now(item) ?? ""));
            html.Append("</tr>");
        }
        html.Append("</table>");
        html.Append("<p style=\"color:#777;font-size:11px\">Sent by VSOL SNMP Collector. ONU and Now columns show the latest reading.</p>");
        html.Append("</body></html>");

        return new EmailMessage(subject, text.ToString(), html.ToString());

        void Cell(string content) => html.Append($"<td style=\"border:1px solid #ccc;vertical-align:top\">{content}</td>");
    }

    public static EmailMessage ComposeTest(string subjectPrefix, string instanceName, string managementIp, DateTime nowUtc, TimeZoneInfo zone)
    {
        var subject = SingleLine($"{subjectPrefix} {instanceName}: test e-mail".Trim());
        var line = $"Test e-mail from VSOL SNMP Collector {instanceName} ({managementIp}) at {Time(nowUtc, zone)} {ZoneLabel(zone, nowUtc)}. SMTP settings work.";
        return new EmailMessage(subject, line, $"<html><body><p>{E(line)}</p></body></html>");
    }

    /// <summary>For example "OLT unreachable, 2 new ONU alerts, 1 cleared".</summary>
    public static string Summary(IReadOnlyList<PendingNotification> items)
    {
        var parts = new List<string>();
        var olt = items.Where(i => i.AlertType == AlertEvaluator.OltUnreachable).ToList();
        if (olt.Count > 0) parts.Add(olt[^1].IsRaised ? "OLT unreachable" : "OLT reachable again");
        var onu = items.Where(i => i.AlertType != AlertEvaluator.OltUnreachable).ToList();
        var raised = onu.Count(i => i.IsRaised);
        var cleared = onu.Count - raised;
        if (raised > 0) parts.Add($"{raised} new ONU alert{(raised == 1 ? "" : "s")}");
        if (cleared > 0) parts.Add($"{cleared} cleared");
        return parts.Count > 0 ? string.Join(", ", parts) : "no events";
    }

    private static string Target(PendingNotification item) =>
        item.IsOnu
            ? string.Join("  ", new[] { $"ONU {item.PonIndex}/{item.OnuIndex}", item.SerialNumber, item.OnuName }.Where(s => !string.IsNullOrWhiteSpace(s)))
            : "OLT";

    private static string? Now(PendingNotification item)
    {
        if (!item.IsOnu) return null;
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(item.OnuStatus)) parts.Add(item.OnuStatus!);
        if (item.RxPowerDbm is { } rx) parts.Add($"Rx {rx.ToString("0.00", CultureInfo.InvariantCulture)} dBm");
        if (item.TxPowerDbm is { } tx) parts.Add($"Tx {tx.ToString("0.00", CultureInfo.InvariantCulture)} dBm");
        return parts.Count > 0 ? string.Join(", ", parts) : null;
    }

    private static string Time(DateTime utc, TimeZoneInfo zone) =>
        TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), zone).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    private static string ZoneLabel(TimeZoneInfo zone, DateTime utc)
    {
        var offset = zone.GetUtcOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc));
        return $"UTC{(offset < TimeSpan.Zero ? "-" : "+")}{offset.Duration():hh\\:mm}";
    }

    private static string E(string value) => WebUtility.HtmlEncode(value);

    /// <summary>Subjects must not contain line breaks (header injection, broken headers).</summary>
    private static string SingleLine(string value)
    {
        var text = new string(value.Select(c => char.IsControl(c) ? ' ' : c).ToArray());
        return text.Length > 200 ? text[..200] : text;
    }
}
