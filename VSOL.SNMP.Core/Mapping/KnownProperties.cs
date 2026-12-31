using VSOL.SNMP.Core.Onu;

namespace VSOL.SNMP.Core.Mapping;

public enum ValueKind { Text, Number }

/// <summary>
/// Storage rules for a property: kind, maximum text length (matches the SQL column), valid numeric range and
/// decimal places. Converted numbers outside the range are stored as NULL with the raw value kept.
/// </summary>
public sealed record PropertyInfo(string Name, ValueKind Kind, int MaxLength = 0, decimal? Min = null, decimal? Max = null, int Decimals = 0);

public static class KnownProperties
{
    private static PropertyInfo T(string name, int length) => new(name, ValueKind.Text, length);
    private static PropertyInfo N(string name, decimal? min, decimal? max, int decimals = 0) => new(name, ValueKind.Number, 0, min, max, decimals);

    private const decimal MaxCounter = 99_999_999_999_999_999_999m; // decimal(20,0)

    public static readonly IReadOnlyDictionary<MappingScope, IReadOnlyDictionary<string, PropertyInfo>> ByScope =
        new Dictionary<MappingScope, IReadOnlyDictionary<string, PropertyInfo>>
        {
            [MappingScope.Olt] = Index(
                T("Model", 100), T("SysName", 200), T("SysObjectId", 200), N("UptimeTicks", 0, long.MaxValue),
                N("DeviceUptimeSeconds", 0, long.MaxValue),
                T("SerialNumber", 64), T("MacAddress", 17), T("HardwareVersion", 100), T("FirmwareVersion", 100),
                N("CpuPercent", 0, 100, 2), N("MemoryPercent", 0, 100, 2), N("TemperatureC", -60, 200, 2),
                T("PowerSupplyStatus", 32)),
            [MappingScope.Pon] = Index(
                T("Name", 100), T("AdminStatus", 32), T("OperStatus", 32),
                N("RegisteredOnus", 0, 100_000), N("OnlineOnus", 0, 100_000), N("OfflineOnus", 0, 100_000),
                N("TxPowerDbm", -60, 20, 2), N("InOctets", 0, MaxCounter), N("OutOctets", 0, MaxCounter)),
            [MappingScope.Onu] = Index(
                N("PonIndex", 0, int.MaxValue), N("OnuIndex", 0, int.MaxValue), T("SerialNumber", 32),
                T("Name", 200), T("Description", 400), T("Vendor", 100), T("Model", 100), T("MacAddress", 17),
                T("HardwareVersion", 100), T("FirmwareVersion", 100), T("Status", 32), T("LastDisconnectReason", 200),
                N("RxPowerDbm", -60, 20, 2), N("TxPowerDbm", -60, 20, 2), N("OltRxPowerDbm", -60, 20, 2),
                N("DistanceM", 0, 100_000), N("TemperatureC", -60, 200, 2), N("VoltageV", 0, 100, 3),
                N("BiasCurrentMa", 0, 1000, 3), N("InOctets", 0, MaxCounter), N("OutOctets", 0, MaxCounter),
                // Collector-only inputs (never stored): registered auth info and auth mode, used as serial fallback.
                T(OnuRules.AuthInfo, 64), T(OnuRules.AuthMode, 32))
        };

    public static PropertyInfo? Find(MappingScope scope, string property) =>
        ByScope[scope].TryGetValue(property, out var info) ? info : null;

    private static IReadOnlyDictionary<string, PropertyInfo> Index(params PropertyInfo[] items) =>
        items.ToDictionary(i => i.Name, StringComparer.Ordinal);
}
