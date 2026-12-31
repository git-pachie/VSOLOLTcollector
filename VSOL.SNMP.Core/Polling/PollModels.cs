using VSOL.SNMP.Core.Conversion;

namespace VSOL.SNMP.Core.Polling;

public sealed record AlertData(string Type, string Severity, string Message);

/// <summary>One PON port or ONU row. IndexKey is the SNMP instance index after the column OID.</summary>
public sealed class RowData
{
    public required string IndexKey { get; init; }
    public int PonIndex { get; set; }
    public int? OnuIndex { get; set; }
    public string? SerialNumber { get; set; }
    public Dictionary<string, ConvertedValue> Values { get; } = new(StringComparer.Ordinal);
    public List<AlertData> Alerts { get; } = [];
}

/// <summary>Result for a table scope. Success is false when any column walk did not complete.</summary>
public sealed record ScopeResult(bool Success, IReadOnlyList<RowData> Rows, string? Error);

public sealed record PollData(
    bool OltReachable,
    IReadOnlyDictionary<string, ConvertedValue> OltValues,
    ScopeResult? Pon,
    ScopeResult? Onu,
    IReadOnlyList<string> Errors,
    int Requests);

public enum PollOutcome { Success, Partial, Unreachable, Failed }

public sealed record PollLogEntry(
    int OltId,
    DateTime StartedAtUtc,
    DateTime CompletedAtUtc,
    PollOutcome Outcome,
    int? PonCount,
    int? OnuCount,
    int Requests,
    string? Message);

public sealed record PollCycleResult(PollOutcome Outcome, int? PonCount, int? OnuCount, IReadOnlyList<string> Errors);
