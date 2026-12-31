using System.Globalization;
using System.Text.RegularExpressions;
using VSOL.SNMP.Core.Mapping;
using VSOL.SNMP.Core.Onu;

namespace VSOL.SNMP.Core.Conversion;

/// <summary>An SNMP value independent of the SNMP library. Number is set for integer types.</summary>
public sealed record SnmpRawValue(string DataType, string Text, byte[]? Bytes = null, decimal? Number = null)
{
    public bool IsException => DataType is "NoSuchObject" or "NoSuchInstance" or "EndOfMibView";

    /// <summary>The raw value as stored for audit: the number when numeric, otherwise the text.</summary>
    public string RawText => Number?.ToString(CultureInfo.InvariantCulture) ?? Text;
}

/// <summary>Converted value plus the raw value it came from. Value is string, decimal, or null when unavailable.</summary>
public sealed record ConvertedValue(string Raw, object? Value)
{
    public bool IsAvailable => Value is not null;
    public decimal? Number => Value as decimal?;
    public string? Text => Value as string;
}

public static partial class ValueConverter
{
    [GeneratedRegex(@"^\s*([-+]?\d+(?:\.\d+)?)")]
    private static partial Regex LeadingNumber();

    [GeneratedRegex(@"^[0-9A-Fa-f]{2}([:\-. ]?[0-9A-Fa-f]{2}){5}$")]
    private static partial Regex MacText();

    public static ConvertedValue Convert(OidMapping mapping, SnmpRawValue raw)
    {
        var rawText = Truncate(raw.RawText, 64);
        if (raw.IsException) return new ConvertedValue(raw.DataType, null);
        if (mapping.InvalidValues.Any(v => string.Equals(v.Trim(), raw.RawText.Trim(), StringComparison.OrdinalIgnoreCase)))
            return new ConvertedValue(rawText, null);

        object? value = mapping.Conversion switch
        {
            ConversionType.Text => NullIfEmpty(raw.Text.Trim()),
            ConversionType.Integer => ParseNumber(raw) is { } n ? decimal.Truncate(n) : null,
            ConversionType.Scaled => ParseNumber(raw) is { } n ? n * mapping.Scale + mapping.Offset : null,
            ConversionType.Log10Milliwatt => ToDbm(ParseNumber(raw), mapping),
            ConversionType.Status => mapping.ValueMap.TryGetValue(raw.RawText.Trim(), out var mapped) ? mapped : "Unknown",
            ConversionType.Hex => raw.Bytes is { Length: > 0 } b ? System.Convert.ToHexString(b) : NullIfEmpty(raw.Text.Trim()),
            ConversionType.MacAddress => FormatMac(raw),
            ConversionType.GponSerial => SerialNormalizer.Normalize(raw.Text, raw.Bytes),
            ConversionType.DurationText => ParseDurationSeconds(raw.Text),
            _ => null
        };

        return new ConvertedValue(rawText, ApplyStorageRules(mapping, value));
    }

    /// <summary>Rounds, range-checks and truncates to the SQL column definition for the property.</summary>
    private static object? ApplyStorageRules(OidMapping mapping, object? value)
    {
        var info = KnownProperties.Find(mapping.Scope, mapping.Property);
        if (info is null || value is null) return value;
        switch (value)
        {
            case decimal number:
                if (info.Kind != ValueKind.Number) return null;
                number = Math.Round(number, info.Decimals, MidpointRounding.AwayFromZero);
                if (number < info.Min || number > info.Max) return null;
                return number;
            case string text:
                if (info.Kind != ValueKind.Text) return null;
                return Truncate(text, info.MaxLength);
            default:
                return null;
        }
    }

    private static decimal? ParseNumber(SnmpRawValue raw)
    {
        if (raw.Number is { } n) return n;
        var match = LeadingNumber().Match(raw.Text);
        return match.Success && decimal.TryParse(match.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : null;
    }

    private static decimal? ToDbm(decimal? value, OidMapping mapping)
    {
        if (value is null) return null;
        var milliwatts = (double)(value.Value * mapping.Scale);
        if (milliwatts <= 0) return null;
        return (decimal)(10 * Math.Log10(milliwatts)) + mapping.Offset;
    }

    private static string? FormatMac(SnmpRawValue raw)
    {
        if (raw.Bytes is { Length: 6 } bytes) return string.Join(":", bytes.Select(b => b.ToString("X2", CultureInfo.InvariantCulture)));
        var text = raw.Text.Trim();
        if (!MacText().IsMatch(text)) return null;
        var hex = new string(text.Where(Uri.IsHexDigit).ToArray()).ToUpperInvariant();
        return string.Join(":", Enumerable.Range(0, 6).Select(i => hex.Substring(i * 2, 2)));
    }

    [GeneratedRegex(@"^\s*(?:(?<d>\d+)\s*Days?)?\s*(?:(?<h>\d+)\s*Hours?)?\s*(?:(?<m>\d+)\s*Minutes?)?\s*(?:(?<s>\d+)\s*Seconds?)?\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex WordDuration();

    [GeneratedRegex(@"^\s*(?:(?<d>\d+)\s+)?(?<h>\d+):(?<m>\d{2}):(?<s>\d{2})\s*$")]
    private static partial Regex ClockDuration();

    /// <summary>Seconds from "10 Days 23 Hours 8 Minutes 21 Seconds", "8 03:31:29" or "03:03:59"; null otherwise.</summary>
    public static decimal? ParseDurationSeconds(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var match = ClockDuration().Match(text);
        if (!match.Success)
        {
            match = WordDuration().Match(text);
            if (!match.Success || !(match.Groups["d"].Success || match.Groups["h"].Success || match.Groups["m"].Success || match.Groups["s"].Success))
                return null;
        }
        decimal Part(string name) => match.Groups[name].Success ? decimal.Parse(match.Groups[name].Value, CultureInfo.InvariantCulture) : 0;
        return Part("d") * 86400 + Part("h") * 3600 + Part("m") * 60 + Part("s");
    }

    private static string? NullIfEmpty(string value) => value.Length == 0 ? null : value;

    private static string Truncate(string value, int max) => max > 0 && value.Length > max ? value[..max] : value;
}
