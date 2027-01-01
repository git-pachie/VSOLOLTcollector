using System.Text.RegularExpressions;

namespace VSOL.SNMP.Worker;

/// <summary>
/// The appsettings.Production.json shipped in the publish folder marks values to replace as "&lt;...&gt;".
/// Reports settings that still contain such a placeholder. Messages name the setting, never its value.
/// </summary>
public static partial class PlaceholderCheck
{
    private static readonly string[] AlwaysRequired =
        ["Polling:InstanceName", "Snmp:TargetIp", "Snmp:Community", "ConnectionStrings:SnmpDb"];

    private static readonly string[] EmailRequired =
        ["SmtpEmail:Host", "SmtpEmail:Username", "SmtpEmail:Password", "SmtpEmail:FromEmail"];

    [GeneratedRegex("<[^<>]+>")]
    private static partial Regex Placeholder();

    public static bool HasPlaceholder(string? value) => value is not null && Placeholder().IsMatch(value);

    public static IReadOnlyList<string> Find(IConfiguration configuration, bool emailInUse)
    {
        var keys = AlwaysRequired.AsEnumerable();
        if (emailInUse)
            keys = keys.Concat(EmailRequired)
                .Concat(configuration.GetSection("Notifications:Recipients").GetChildren().Select(c => c.Path));
        return keys
            .Where(key => HasPlaceholder(configuration[key]))
            .Select(key => $"{key} still has a <...> placeholder. Replace it in appsettings.Production.json (or run install-service.cmd).")
            .ToList();
    }
}
