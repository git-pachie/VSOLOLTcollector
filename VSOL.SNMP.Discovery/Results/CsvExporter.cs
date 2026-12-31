using System.Globalization;
using System.Text;

namespace VSOL.SNMP.Discovery.Results;

/// <summary>RFC 4180 CSV export. Records contain device data only; credentials are never part of a record.</summary>
public static class CsvExporter
{
    public static readonly string[] Header = ["OID", "DataType", "RawValue", "RawHex", "WalkCategory", "SourceIP", "CollectedAtUtc"];

    public static string Escape(string? value)
    {
        value ??= "";
        var needsQuotes = value.IndexOfAny([',', '"', '\r', '\n']) >= 0 || value.Length != value.Trim().Length;
        return needsQuotes ? "\"" + value.Replace("\"", "\"\"") + "\"" : value;
    }

    public static string FormatRow(OidRecord r) => string.Join(",", new[]
    {
        r.Oid, r.DataType, r.RawValue, r.RawHex, r.WalkCategory, r.SourceIp,
        r.CollectedAtUtc.ToString("O", CultureInfo.InvariantCulture)
    }.Select(Escape));

    public static void Write(string path, IEnumerable<OidRecord> records)
    {
        // UTF-8 with BOM so Excel detects the encoding.
        using var writer = new StreamWriter(path, false, new UTF8Encoding(true)) { NewLine = "\r\n" };
        writer.WriteLine(string.Join(",", Header));
        foreach (var record in records) writer.WriteLine(FormatRow(record));
    }

    public static string BuildPath(string folder, string prefix)
    {
        Directory.CreateDirectory(folder);
        var safePrefix = string.Concat(prefix.Select(c => char.IsLetterOrDigit(c) || c == '-' ? c : '_'));
        return Path.Combine(folder, $"{safePrefix}-{DateTime.UtcNow:yyyyMMdd-HHmmssfff}.csv");
    }
}
