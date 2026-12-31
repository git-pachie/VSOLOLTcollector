using VSOL.SNMP.Infrastructure.Snmp;

namespace VSOL.SNMP.Discovery;

/// <summary>
/// Settings bound from the "Snmp" configuration section.
/// Community is read only from user-secrets or environment variables, never from appsettings.json.
/// </summary>
public sealed class DiscoverySettings
{
    public string TargetIp { get; set; } = "192.168.111.201";
    public int Port { get; set; } = 161;
    public int TimeoutMs { get; set; } = 5000;
    public int Retries { get; set; } = 2;
    public int MaxRepetitions { get; set; } = 10;
    public int MaxResults { get; set; } = 50000;
    public int MaxDurationSeconds { get; set; } = 900;
    public string? ResultsFolder { get; set; }
    public string? Community { get; set; }

    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();
        if (Port is < 1 or > 65535) errors.Add("Port must be 1-65535.");
        if (TimeoutMs is < 100 or > 60000) errors.Add("TimeoutMs must be 100-60000.");
        if (Retries is < 0 or > 10) errors.Add("Retries must be 0-10.");
        if (MaxRepetitions is < 1 or > 100) errors.Add("MaxRepetitions must be 1-100.");
        if (MaxResults is < 1 or > 1_000_000) errors.Add("MaxResults must be 1-1000000.");
        if (MaxDurationSeconds is < 1 or > 86400) errors.Add("MaxDurationSeconds must be 1-86400.");
        return errors;
    }

    public WalkSettings ToWalkSettings() =>
        new(Retries, MaxRepetitions, MaxResults, TimeSpan.FromSeconds(MaxDurationSeconds));

    public string GetResultsFolder() =>
        string.IsNullOrWhiteSpace(ResultsFolder)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "VSOL-SNMP-Results")
            : ResultsFolder;
}
