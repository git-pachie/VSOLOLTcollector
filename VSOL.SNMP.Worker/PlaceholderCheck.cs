using System.Text.RegularExpressions;

namespace VSOL.SNMP.Worker;

/// <summary>
/// The appsettings.Production.json shipped in the publish folder marks values to replace as "&lt;...&gt;".
/// Reports settings that still contain such a placeholder. Messages name the setting, never its value.
/// </summary>
public static partial class PlaceholderCheck
{
    private static readonly string[] EmailRequired =
        ["SmtpEmail:Host", "SmtpEmail:Username", "SmtpEmail:Password", "SmtpEmail:FromEmail"];

    [GeneratedRegex("<[^<>]+>")]
    private static partial Regex Placeholder();

    public static bool HasPlaceholder(string? value) => value is not null && Placeholder().IsMatch(value);

    public static IReadOnlyList<string> Find(IConfiguration configuration, IReadOnlyList<CollectorDevice> devices, bool emailInUse)
    {
        var problems = new List<string>();

        // Per device: the values actually used (after the shared Snmp:Community fallback).
        foreach (var device in devices)
        {
            if (HasPlaceholder(device.Polling.InstanceName)) problems.Add(Message($"{device.Name}: InstanceName"));
            if (HasPlaceholder(device.Snmp.TargetIp)) problems.Add(Message($"{device.Name}: TargetIp"));
            if (HasPlaceholder(device.Snmp.Community)) problems.Add(Message($"{device.Name}: community ({device.CommunityKey})"));
        }

        var keys = new List<string> { "ConnectionStrings:SnmpDb" };
        if (emailInUse)
            keys.AddRange(EmailRequired.Concat(configuration.GetSection("Notifications:Recipients").GetChildren().Select(c => c.Path)));
        problems.AddRange(keys.Where(key => HasPlaceholder(configuration[key])).Select(Message));
        return problems;

        static string Message(string setting) =>
            $"{setting} still has a <...> placeholder. Replace it in appsettings.Production.json (or run install-service.cmd).";
    }
}
