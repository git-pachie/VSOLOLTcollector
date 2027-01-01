using VSOL.SNMP.Core;
using VSOL.SNMP.Infrastructure.Snmp;

namespace VSOL.SNMP.Worker;

/// <summary>
/// One OLT in the "SNMPDevices" array. One service polls every enabled device, each on its own schedule.
/// CommunityName is a secret: set it in appsettings.Production.json (same array position) or user-secrets,
/// never in appsettings.json. When empty, the shared "Snmp:Community" is used.
/// </summary>
public sealed class SnmpDeviceOptions
{
    public const string Section = "SNMPDevices";

    public string? Identifier { get; set; }
    /// <summary>Accepted spelling variant of <see cref="Identifier"/>.</summary>
    public string? Identifer { get; set; }
    public bool Enabled { get; set; } = true;

    public string TargetIp { get; set; } = "";
    public string? CommunityName { get; set; }
    public int Port { get; set; } = 161;
    public int TimeoutMs { get; set; } = 5000;
    public int Retries { get; set; } = 2;
    public int MaxRepetitions { get; set; } = 10;
    public int MaxResults { get; set; } = 20000;
    public int MaxDurationSeconds { get; set; } = 120;

    public string InstanceName { get; set; } = "";
    public int PollingIntervalSeconds { get; set; } = 300;
    public OnuIndexMode PollingOnuIndexMode { get; set; } = OnuIndexMode.PonOnu;
    public OnuTableAccess PollingOnuTableAccess { get; set; } = OnuTableAccess.Get;
    public string PollingTableIndexPrefix { get; set; } = "auto";
    public string? PollingIfNamePattern { get; set; }

    /// <summary>Identifier, or the instance name when no identifier is set.</summary>
    public string Name => !string.IsNullOrWhiteSpace(Identifier) ? Identifier!
        : !string.IsNullOrWhiteSpace(Identifer) ? Identifer! : InstanceName;

    public SnmpOptions ToSnmpOptions(string? defaultCommunity) => new()
    {
        TargetIp = TargetIp,
        Community = string.IsNullOrWhiteSpace(CommunityName) ? defaultCommunity : CommunityName,
        Port = Port,
        TimeoutMs = TimeoutMs,
        Retries = Retries,
        MaxRepetitions = MaxRepetitions,
        MaxResults = MaxResults,
        MaxDurationSeconds = MaxDurationSeconds
    };

    public PollingOptions ToPollingOptions()
    {
        var polling = new PollingOptions
        {
            InstanceName = InstanceName,
            IntervalSeconds = PollingIntervalSeconds,
            OnuIndexMode = PollingOnuIndexMode,
            OnuTableAccess = PollingOnuTableAccess,
            TableIndexPrefix = PollingTableIndexPrefix
        };
        if (!string.IsNullOrWhiteSpace(PollingIfNamePattern)) polling.IfNamePattern = PollingIfNamePattern;
        return polling;
    }
}

/// <summary>A device ready to poll: its name, SNMP settings and polling settings.</summary>
public sealed record CollectorDevice(string Name, SnmpOptions Snmp, PollingOptions Polling, string CommunityKey);

public static class DeviceConfiguration
{
    /// <summary>
    /// Reads "SNMPDevices". Without it (older installs), one device is built from the "Snmp" and "Polling" sections.
    /// Returns the devices and the configuration errors (messages name the device, never secret values).
    /// </summary>
    public static (IReadOnlyList<CollectorDevice> Devices, IReadOnlyList<string> Errors) Load(IConfiguration configuration)
    {
        var errors = new List<string>();
        var devices = new List<CollectorDevice>();
        var defaultCommunity = configuration["Snmp:Community"];
        var section = configuration.GetSection(SnmpDeviceOptions.Section);

        if (section.GetChildren().Any())
        {
            var entries = section.GetChildren().ToList();
            for (var i = 0; i < entries.Count; i++)
            {
                var options = entries[i].Get<SnmpDeviceOptions>() ?? new SnmpDeviceOptions();
                if (!options.Enabled) continue;
                var label = string.IsNullOrWhiteSpace(options.Name) ? $"{SnmpDeviceOptions.Section}[{i}]" : options.Name;
                var communityKey = string.IsNullOrWhiteSpace(options.CommunityName) ? "Snmp:Community" : $"{SnmpDeviceOptions.Section}:{i}:CommunityName";
                var device = new CollectorDevice(label, options.ToSnmpOptions(defaultCommunity), options.ToPollingOptions(), communityKey);
                errors.AddRange(Validate(device).Select(e => $"{label}: {e}"));
                devices.Add(device);
            }
            if (devices.Count == 0) errors.Add($"{SnmpDeviceOptions.Section}: no enabled device.");
        }
        else
        {
            var snmp = configuration.GetSection(SnmpOptions.Section).Get<SnmpOptions>() ?? new SnmpOptions();
            var polling = configuration.GetSection(PollingOptions.Section).Get<PollingOptions>() ?? new PollingOptions();
            var device = new CollectorDevice(string.IsNullOrWhiteSpace(polling.InstanceName) ? "OLT" : polling.InstanceName, snmp, polling, "Snmp:Community");
            errors.AddRange(Validate(device));
            devices.Add(device);
        }

        foreach (var duplicate in devices.GroupBy(d => d.Name, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
            errors.Add($"{SnmpDeviceOptions.Section}: Identifier \"{duplicate.Key}\" is used by more than one device.");
        foreach (var duplicate in devices.Where(d => d.Polling.InstanceName.Length > 0)
                     .GroupBy(d => d.Polling.InstanceName, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
            errors.Add($"{SnmpDeviceOptions.Section}: InstanceName \"{duplicate.Key}\" is used by more than one device.");
        foreach (var duplicate in devices.GroupBy(d => $"{d.Snmp.TargetIp}:{d.Snmp.Port}").Where(g => g.Count() > 1))
            errors.Add($"{SnmpDeviceOptions.Section}: {duplicate.Key} is polled by more than one device ({string.Join(", ", duplicate.Select(d => d.Name))}).");

        return (devices, errors);
    }

    private static IEnumerable<string> Validate(CollectorDevice device) =>
        device.Snmp.Validate().Concat(device.Polling.Validate());
}
