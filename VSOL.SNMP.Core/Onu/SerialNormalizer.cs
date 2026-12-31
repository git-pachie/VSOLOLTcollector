using System.Text;

namespace VSOL.SNMP.Core.Onu;

/// <summary>
/// Normalises GPON ONU serial numbers so the same ONU matches however the OLT or a person writes it.
/// A GPON serial is 4 vendor letters plus 4 bytes, shown as "VSOL1234ABCD" or as 16 hex digits "56534F4C1234ABCD".
/// The same rules are implemented in SQL by dbo.fn_SnmpNormalizeSerial; keep both in step.
/// </summary>
public static class SerialNormalizer
{
    public static string? Normalize(string? text, byte[]? bytes = null)
    {
        // Binary form: 4 ASCII vendor letters followed by 4 raw bytes.
        if (bytes is { Length: 8 } && bytes.Take(4).All(b => b is >= (byte)'A' and <= (byte)'Z'))
            return Encoding.ASCII.GetString(bytes, 0, 4) + Convert.ToHexString(bytes, 4, 4);

        if (string.IsNullOrWhiteSpace(text)) return null;
        var cleaned = new string(text.Where(c => c is not (' ' or ':' or '-' or '.' or '\t')).ToArray()).ToUpperInvariant();
        if (cleaned.Length == 0) return null;

        // Hex form: the first 8 hex digits are the vendor letters.
        if (cleaned.Length == 16 && cleaned.All(Uri.IsHexDigit))
        {
            var vendor = Convert.FromHexString(cleaned[..8]);
            if (vendor.All(b => b is >= (byte)'A' and <= (byte)'Z'))
                return Encoding.ASCII.GetString(vendor) + cleaned[8..];
        }
        return cleaned.Length > 32 ? cleaned[..32] : cleaned;
    }
}
