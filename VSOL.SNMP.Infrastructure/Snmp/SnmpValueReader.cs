using System.Text;
using Lextm.SharpSnmpLib;
using VSOL.SNMP.Core.Conversion;

namespace VSOL.SNMP.Infrastructure.Snmp;

/// <summary>Converts SharpSnmpLib values to the library-independent SnmpRawValue used by Core.</summary>
public static class SnmpValueReader
{
    public static SnmpRawValue Read(ISnmpData data) => data switch
    {
        Integer32 i => new(data.TypeCode.ToString(), i.ToInt32().ToString(), Number: i.ToInt32()),
        Counter32 c => new(data.TypeCode.ToString(), c.ToUInt32().ToString(), Number: c.ToUInt32()),
        Gauge32 g => new(data.TypeCode.ToString(), g.ToUInt32().ToString(), Number: g.ToUInt32()),
        Counter64 c => new(data.TypeCode.ToString(), c.ToUInt64().ToString(), Number: c.ToUInt64()),
        TimeTicks t => new(data.TypeCode.ToString(), t.ToUInt32().ToString(), Number: t.ToUInt32()),
        OctetString s => new(data.TypeCode.ToString(), ToText(s.GetRaw()), s.GetRaw()),
        _ => new(data.TypeCode.ToString(), data.ToString() ?? "")
    };

    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    /// <summary>Text for readable strings (trailing NULs removed); otherwise empty, leaving the bytes to the converter.</summary>
    private static string ToText(byte[] bytes)
    {
        var length = bytes.Length;
        while (length > 0 && bytes[length - 1] == 0) length--;
        try
        {
            var text = StrictUtf8.GetString(bytes, 0, length);
            return text.Any(c => char.IsControl(c) && c is not ('\t' or '\r' or '\n')) ? "" : text;
        }
        catch (DecoderFallbackException) { return ""; }
    }
}
