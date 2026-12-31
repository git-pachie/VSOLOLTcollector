namespace VSOL.SNMP.Infrastructure.Snmp;

/// <summary>
/// "Snmp" configuration section shared by Discovery and Worker. Community must come from a server-only
/// appsettings.Production.json, user-secrets or an environment variable, never from the committed appsettings.json.
/// </summary>
public sealed class SnmpOptions
{
    public const string Section = "Snmp";

    public string TargetIp { get; set; } = "192.168.111.201";
    public int Port { get; set; } = 161;
    public int TimeoutMs { get; set; } = 5000;
    public int Retries { get; set; } = 2;
    public int MaxRepetitions { get; set; } = 10;
    public int MaxResults { get; set; } = 50000;
    public int MaxDurationSeconds { get; set; } = 120;
    public string? Community { get; set; }

    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();
        if (!System.Net.IPAddress.TryParse(TargetIp, out _)) errors.Add("Snmp:TargetIp must be an IP address.");
        if (Port is < 1 or > 65535) errors.Add("Snmp:Port must be 1-65535.");
        if (TimeoutMs is < 100 or > 60000) errors.Add("Snmp:TimeoutMs must be 100-60000.");
        if (Retries is < 0 or > 10) errors.Add("Snmp:Retries must be 0-10.");
        if (MaxRepetitions is < 1 or > 100) errors.Add("Snmp:MaxRepetitions must be 1-100.");
        if (MaxResults is < 1 or > 1_000_000) errors.Add("Snmp:MaxResults must be 1-1000000.");
        if (MaxDurationSeconds is < 1 or > 86400) errors.Add("Snmp:MaxDurationSeconds must be 1-86400.");
        if (string.IsNullOrWhiteSpace(Community)) errors.Add("Snmp:Community is not set (appsettings.Production.json, user-secrets or environment variable).");
        return errors;
    }

    public WalkSettings ToWalkSettings() => new(Retries, MaxRepetitions, MaxResults, TimeSpan.FromSeconds(MaxDurationSeconds));
}
