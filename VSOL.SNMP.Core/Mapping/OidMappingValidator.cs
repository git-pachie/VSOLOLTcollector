using System.Text.RegularExpressions;

namespace VSOL.SNMP.Core.Mapping;

public static partial class OidMappingValidator
{
    [GeneratedRegex(@"^\d+(\.\d+)+$")]
    private static partial Regex OidPattern();

    private static readonly HashSet<ConversionType> NumericConversions =
        [ConversionType.Integer, ConversionType.Scaled, ConversionType.Log10Milliwatt, ConversionType.DurationText];

    public static IReadOnlyList<string> Validate(IEnumerable<OidMapping> mappings)
    {
        var errors = new List<string>();
        var seen = new HashSet<(MappingScope, string)>();
        foreach (var m in mappings)
        {
            var label = $"{m.Scope}.{m.Property} ({m.Oid})";
            var info = KnownProperties.Find(m.Scope, m.Property);
            if (info is null) { errors.Add($"{label}: unknown property for scope {m.Scope}."); continue; }
            if (!OidPattern().IsMatch(m.Oid)) errors.Add($"{label}: OID must be dotted numbers without a leading dot.");
            if (!m.Enabled) continue;

            if (!seen.Add((m.Scope, m.Property))) errors.Add($"{label}: more than one enabled mapping for this property.");
            if (info.Kind == ValueKind.Number && !NumericConversions.Contains(m.Conversion))
                errors.Add($"{label}: numeric property needs Integer, Scaled, Log10Milliwatt or DurationText conversion.");
            if (m.Scope == MappingScope.Olt && m.IndexSource != IndexSource.Table)
                errors.Add($"{label}: OLT scalars are read with GET; IndexSource must be Table.");
            if (info.Kind == ValueKind.Text && NumericConversions.Contains(m.Conversion))
                errors.Add($"{label}: text property cannot use a numeric conversion.");
            if (m.Conversion == ConversionType.Status && m.ValueMap.Count == 0)
                errors.Add($"{label}: Status conversion needs a ValueMap.");
            if (m.Conversion is ConversionType.Scaled or ConversionType.Log10Milliwatt && m.Scale == 0)
                errors.Add($"{label}: Scale cannot be 0.");
        }
        return errors;
    }
}
