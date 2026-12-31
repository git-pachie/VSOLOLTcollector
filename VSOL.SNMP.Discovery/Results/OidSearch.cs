namespace VSOL.SNMP.Discovery.Results;

public static class OidSearch
{
    /// <summary>
    /// A term made of digits and at least one dot is treated as an OID subtree (".1.3.6" and "1.3.6" are equal),
    /// so "1.3.6.1.2.1.1" does not match "1.3.6.1.2.1.11". Any other term is a case-insensitive
    /// substring match on OID, RawValue and RawHex.
    /// </summary>
    public static IEnumerable<OidRecord> Find(IEnumerable<OidRecord> records, string term)
    {
        term = term.Trim();
        if (term.Length == 0) return [];

        var oidTerm = term.TrimStart('.');
        if (oidTerm.Contains('.') && oidTerm.All(c => char.IsDigit(c) || c == '.') && !oidTerm.EndsWith('.'))
            return records.Where(r => r.Oid == oidTerm || r.Oid.StartsWith(oidTerm + ".", StringComparison.Ordinal));

        return records.Where(r =>
            r.Oid.Contains(term, StringComparison.OrdinalIgnoreCase) ||
            r.RawValue.Contains(term, StringComparison.OrdinalIgnoreCase) ||
            r.RawHex.Contains(term, StringComparison.OrdinalIgnoreCase));
    }
}
