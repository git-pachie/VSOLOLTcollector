using System.Globalization;
using System.Text;
using Lextm.SharpSnmpLib;

namespace VSOL.SNMP.Discovery.Results;

/// <summary>One collected OID value, in the shape exported to CSV.</summary>
public sealed record OidRecord(
    string Oid,
    string DataType,
    string RawValue,
    string RawHex,
    string WalkCategory,
    string SourceIp,
    DateTime CollectedAtUtc)
{
    public static OidRecord From(Variable variable, string category, string sourceIp, DateTime collectedAtUtc)
    {
        var (raw, hex) = ValueFormatter.Format(variable.Data);
        return new OidRecord(variable.Id.ToString(), variable.Data.TypeCode.ToString(), raw, hex, category, sourceIp, collectedAtUtc);
    }
}

public static class ValueFormatter
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    /// <summary>
    /// RawValue is the agent value without unit conversion. TimeTicks are given as the raw hundredths-of-a-second count.
    /// OctetStrings also get RawHex with every byte; RawValue shows text when the bytes are readable,
    /// otherwise printable ASCII with other bytes shown as '.'.
    /// </summary>
    public static (string RawValue, string RawHex) Format(ISnmpData data)
    {
        switch (data)
        {
            case OctetString octets:
                var bytes = octets.GetRaw();
                return (ToText(bytes), ToHex(bytes));
            case TimeTicks ticks:
                return (ticks.ToUInt32().ToString(CultureInfo.InvariantCulture), "");
            default:
                return (data.ToString() ?? "", "");
        }
    }

    public static string ToHex(byte[] bytes) => string.Join(" ", bytes.Select(b => b.ToString("X2", CultureInfo.InvariantCulture)));

    private static string ToText(byte[] bytes)
    {
        // Agents often pad strings with trailing NULs; RawHex keeps them.
        var length = bytes.Length;
        while (length > 0 && bytes[length - 1] == 0) length--;
        try
        {
            var text = StrictUtf8.GetString(bytes, 0, length);
            if (!text.Any(c => char.IsControl(c) && c is not ('\t' or '\r' or '\n'))) return text;
        }
        catch (DecoderFallbackException) { }
        return new string(bytes.Select(b => b is >= 0x20 and <= 0x7E ? (char)b : '.').ToArray());
    }
}
