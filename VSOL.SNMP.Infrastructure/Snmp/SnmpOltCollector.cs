using System.Net.Sockets;
using System.Text.RegularExpressions;
using Lextm.SharpSnmpLib;
using VSOL.SNMP.Core;
using VSOL.SNMP.Core.Conversion;
using VSOL.SNMP.Core.Mapping;
using VSOL.SNMP.Core.Polling;

namespace VSOL.SNMP.Infrastructure.Snmp;

/// <summary>
/// Read-only collector. OLT scalars use GET; PON and ONU table columns use a GETBULK walk per column.
/// Requests run one at a time to keep load on the OLT low. Rows from different tables are merged on a
/// canonical key: "pon" for PON ports and "pon.onu" for ONUs.
/// </summary>
public sealed class SnmpOltCollector : IOltCollector
{
    public const string IfNameOid = "1.3.6.1.2.1.31.1.1.1.1";

    private readonly ISnmpTransport _transport;
    private readonly WalkSettings _walkSettings;
    private readonly IReadOnlyList<OidMapping> _mappings;
    private readonly PollingOptions _polling;
    private readonly SnmpWalker _walker;
    private readonly uint[] _tablePrefix;
    private readonly Regex _ifNamePattern;
    /// <summary>TableIndexPrefix "auto": V1600GT tables use 0.pon.onu, V1600GS tables pon.onu.</summary>
    private readonly bool _autoPrefix;
    /// <summary>GET prefix found by auto-detection ("0." or ""); kept for the life of the collector.</summary>
    private string? _detectedPrefix;

    public SnmpOltCollector(ISnmpTransport transport, WalkSettings walkSettings, IReadOnlyList<OidMapping> mappings, PollingOptions polling)
    {
        _transport = transport;
        _walkSettings = walkSettings;
        _mappings = mappings;
        _polling = polling;
        _walker = new SnmpWalker(transport, walkSettings);
        _autoPrefix = PollingOptions.IsAutoPrefix(polling.TableIndexPrefix);
        _tablePrefix = _autoPrefix || polling.TableIndexPrefix.Length == 0 ? [] : polling.TableIndexPrefix.Split('.').Select(uint.Parse).ToArray();
        _ifNamePattern = new Regex(polling.IfNamePattern, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    }

    public Task<PollData> CollectAsync(CancellationToken cancellationToken) =>
        Task.Run(() => Collect(cancellationToken), cancellationToken);

    private sealed class Context
    {
        public readonly List<string> Errors = [];
        public int Requests;
        public bool AnyResponse;
        /// <summary>ifIndex to (pon, onu); loaded once per poll when an IfIndex mapping is enabled.</summary>
        public Dictionary<uint, (int Pon, int? Onu)>? Interfaces;
        public string? InterfaceError;
    }

    private PollData Collect(CancellationToken token)
    {
        var context = new Context();
        var oltValues = new Dictionary<string, ConvertedValue>(StringComparer.Ordinal);

        foreach (var mapping in Enabled(MappingScope.Olt))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var variables = GetWithRetry(new ObjectIdentifier(mapping.Oid), context, token);
                context.AnyResponse = true;
                if (variables.Count == 0) { context.Errors.Add($"Olt.{mapping.Property}: empty response"); continue; }
                oltValues[mapping.Property] = ValueConverter.Convert(mapping, SnmpValueReader.Read(variables[0].Data));
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) when (ex is SnmpAgentErrorException or SnmpDecodeException)
            {
                context.AnyResponse = true;
                context.Errors.Add($"Olt.{mapping.Property}: {ex.Message}");
            }
            catch (Exception ex) when (IsTransient(ex))
            {
                context.Errors.Add($"Olt.{mapping.Property}: no response ({ex.GetType().Name})");
                // Nothing has answered yet (after retries): treat the OLT as unreachable instead of timing out on every OID.
                if (!context.AnyResponse) break;
            }
        }

        // Do not spend walk timeouts on an OLT that answered none of the scalar requests.
        if (Enabled(MappingScope.Olt).Any() && !context.AnyResponse)
            return new PollData(false, oltValues, null, null, context.Errors, context.Requests);

        var pon = CollectTable(MappingScope.Pon, context, token);
        var onu = CollectTable(MappingScope.Onu, context, token);
        return new PollData(context.AnyResponse, oltValues, pon, onu, context.Errors, context.Requests);
    }

    private ScopeResult? CollectTable(MappingScope scope, Context context, CancellationToken token)
    {
        var columns = Enabled(scope).ToList();
        if (columns.Count == 0) return null;

        var tableColumns = columns.Where(c => c.IndexSource == IndexSource.Table).ToList();
        var getByIndex = scope == MappingScope.Onu && _polling.OnuTableAccess == OnuTableAccess.Get && tableColumns.Count > 0;

        if ((getByIndex || columns.Any(c => c.IndexSource == IndexSource.IfIndex)) && !LoadInterfaces(context, token))
            return Fail(scope, context, context.InterfaceError!);

        var rows = new Dictionary<string, RowData>(StringComparer.Ordinal);
        if (getByIndex && GetOnuTableColumns(tableColumns, rows, context, token) is { } getError)
            return Fail(scope, context, getError);

        foreach (var mapping in columns)
        {
            if (getByIndex && mapping.IndexSource == IndexSource.Table) continue;
            token.ThrowIfCancellationRequested();
            var result = _walker.Walk(mapping.Oid, token);
            context.Requests += result.Requests;
            if (result.Items.Count > 0 || result.Completed) context.AnyResponse = true;
            if (result.StopReason == WalkStopReason.Cancelled) throw new OperationCanceledException(token);
            if (!result.Completed)
                return Fail(scope, context, $"{scope}.{mapping.Property} walk stopped: {result.StopReason}{(result.Detail is null ? "" : $" ({result.Detail})")}");
            foreach (var range in result.SkippedRanges)
                context.Errors.Add($"{scope}.{mapping.Property}: skipped undecodable value {range}");

            var column = new ObjectIdentifier(mapping.Oid).ToNumerical();
            foreach (var item in result.Items)
            {
                var suffix = item.Variable.Id.ToNumerical()[column.Length..];
                var slot = mapping.IndexSource == IndexSource.IfIndex
                    ? FromIfIndex(scope, suffix, context)
                    : FromTableIndex(scope, suffix);
                if (slot is null) continue;

                var key = slot.Value.Onu is { } onuIndex ? $"{slot.Value.Pon}.{onuIndex}" : $"{slot.Value.Pon}";
                if (!rows.TryGetValue(key, out var row))
                    rows[key] = row = new RowData { IndexKey = key, PonIndex = slot.Value.Pon, OnuIndex = slot.Value.Onu };
                row.Values[mapping.Property] = ValueConverter.Convert(mapping, SnmpValueReader.Read(item.Variable.Data));
            }
        }

        foreach (var row in rows.Values) FinishRow(scope, row);
        return new ScopeResult(true, rows.Values.ToList(), null);
    }

    private const int MaxVarbindsPerGet = 16;

    /// <summary>
    /// Reads table columns with GET for every ONU listed in IF-MIB (ifName "GPON0/p:n"): one request per ONU with
    /// up to 16 OIDs. Returns an error when the OLT stops answering; undecodable values are skipped one by one.
    /// </summary>
    private string? GetOnuTableColumns(List<OidMapping> columns, Dictionary<string, RowData> rows, Context context, CancellationToken token)
    {
        var onus = context.Interfaces!.Values.Where(v => v.Onu is not null).Distinct().OrderBy(v => v.Pon).ThenBy(v => v.Onu).ToList();
        var prefix = _autoPrefix
            ? DetectPrefix(columns[0], onus, context, token)
            : _polling.TableIndexPrefix.Length == 0 ? "" : _polling.TableIndexPrefix + ".";
        foreach (var (pon, onu) in onus)
        {
            var key = $"{pon}.{onu}";
            if (!rows.TryGetValue(key, out var row))
                rows[key] = row = new RowData { IndexKey = key, PonIndex = pon, OnuIndex = onu };

            foreach (var chunk in columns.Chunk(MaxVarbindsPerGet))
            {
                token.ThrowIfCancellationRequested();
                var requested = chunk.Select(c => (Mapping: c, Oid: new ObjectIdentifier($"{c.Oid}.{prefix}{pon}.{onu}"))).ToList();
                IList<Variable> variables;
                try
                {
                    variables = GetManyWithRetry(requested.Select(r => r.Oid).ToList(), context, token);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) when (ex is SnmpDecodeException or SnmpAgentErrorException)
                {
                    // One bad value spoils the whole response: read the OIDs one at a time and skip the bad ones.
                    variables = [];
                    foreach (var (mapping, oid) in requested)
                    {
                        try { variables = [.. variables, .. GetManyWithRetry([oid], context, token)]; }
                        catch (Exception single) when (single is SnmpDecodeException or SnmpAgentErrorException)
                        {
                            context.Errors.Add($"Onu.{mapping.Property} {pon}/{onu}: {single.Message}");
                        }
                        catch (Exception single) when (IsTransient(single))
                        {
                            return $"ONU {pon}/{onu} GET: no response ({single.GetType().Name})";
                        }
                    }
                }
                catch (Exception ex) when (IsTransient(ex))
                {
                    return $"ONU {pon}/{onu} GET: no response ({ex.GetType().Name})";
                }

                context.AnyResponse = true;
                foreach (var variable in variables)
                {
                    var match = requested.FirstOrDefault(r => r.Oid.Equals(variable.Id));
                    if (match.Mapping is null) continue;
                    row.Values[match.Mapping.Property] = ValueConverter.Convert(match.Mapping, SnmpValueReader.Read(variable.Data));
                }
            }
        }
        return null;
    }

    /// <summary>
    /// TableIndexPrefix "auto": asks one column of up to three ONUs with both index styles in one GET and keeps the
    /// style that answers ("0." = V1600GT, "" = V1600GS). Falls back to "0." for this poll if nothing answers.
    /// </summary>
    private string DetectPrefix(OidMapping column, IReadOnlyList<(int Pon, int? Onu)> onus, Context context, CancellationToken token)
    {
        if (_detectedPrefix is not null) return _detectedPrefix;
        foreach (var (pon, onu) in onus.Take(3))
        {
            var withZero = new ObjectIdentifier($"{column.Oid}.0.{pon}.{onu}");
            var without = new ObjectIdentifier($"{column.Oid}.{pon}.{onu}");
            IList<Variable> answer;
            try { answer = GetManyWithRetry([withZero, without], context, token); }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) when (ex is SnmpDecodeException or SnmpAgentErrorException || IsTransient(ex)) { continue; }

            context.AnyResponse = true;
            if (answer.Any(v => v.Id.Equals(withZero) && HasValue(v))) return _detectedPrefix = "0.";
            if (answer.Any(v => v.Id.Equals(without) && HasValue(v))) return _detectedPrefix = "";
        }
        return "0.";

        static bool HasValue(Variable v) =>
            v.Data.TypeCode is not (SnmpType.NoSuchInstance or SnmpType.NoSuchObject or SnmpType.EndOfMibView or SnmpType.Null);
    }

    private IList<Variable> GetManyWithRetry(IList<ObjectIdentifier> oids, Context context, CancellationToken token)
    {
        for (var attempt = 0; ; attempt++)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                context.Requests++;
                return _transport.GetMany(oids);
            }
            catch (Exception ex) when (IsTransient(ex) && attempt < _walkSettings.Retries) { }
        }
    }

    private static ScopeResult Fail(MappingScope scope, Context context, string error)
    {
        context.Errors.Add(error);
        return new ScopeResult(false, [], error);
    }

    /// <summary>Table index: remove the configured prefix, then PonOnu (last two arcs) or Composite (one arc).</summary>
    private (int Pon, int? Onu)? FromTableIndex(MappingScope scope, uint[] suffix)
    {
        if (_autoPrefix && _polling.OnuIndexMode == OnuIndexMode.PonOnu && scope == MappingScope.Onu)
        {
            // 0.pon.onu (V1600GT) or pon.onu (V1600GS). Other three-arc rows, such as the V1600GT header row 1.1.1, are skipped.
            if (suffix.Length == 3 && suffix[0] == 0) suffix = suffix[1..];
            else if (suffix.Length != 2) return null;
        }
        if (suffix.Length < _tablePrefix.Length || !suffix.AsSpan(0, _tablePrefix.Length).SequenceEqual(_tablePrefix)) return null;
        var index = suffix[_tablePrefix.Length..];
        if (index.Length == 0 || index.Any(a => a > int.MaxValue)) return null;
        if (scope == MappingScope.Pon) return ((int)index[^1], null);
        if (_polling.OnuIndexMode == OnuIndexMode.PonOnu)
            return index.Length < 2 ? null : ((int)index[^2], (int)index[^1]);
        return (0, (int)index[^1]);
    }

    /// <summary>IF-MIB index: one arc, the ifIndex. PON rows are interfaces without an ONU number; ONU rows have one.</summary>
    private static (int Pon, int? Onu)? FromIfIndex(MappingScope scope, uint[] suffix, Context context)
    {
        if (suffix.Length != 1 || context.Interfaces is null || !context.Interfaces.TryGetValue(suffix[0], out var slot)) return null;
        return scope switch
        {
            MappingScope.Pon when slot.Onu is null => slot,
            MappingScope.Onu when slot.Onu is not null => slot,
            _ => null
        };
    }

    private bool LoadInterfaces(Context context, CancellationToken token)
    {
        if (context.Interfaces is not null) return true;
        if (context.InterfaceError is not null) return false;

        var result = _walker.Walk(IfNameOid, token);
        context.Requests += result.Requests;
        if (result.Items.Count > 0 || result.Completed) context.AnyResponse = true;
        if (result.StopReason == WalkStopReason.Cancelled) throw new OperationCanceledException(token);
        if (!result.Completed)
        {
            context.InterfaceError = $"ifName walk stopped: {result.StopReason}{(result.Detail is null ? "" : $" ({result.Detail})")}";
            return false;
        }

        var map = new Dictionary<uint, (int, int?)>();
        foreach (var item in result.Items)
        {
            var name = SnmpValueReader.Read(item.Variable.Data).Text.Trim();
            var match = _ifNamePattern.Match(name);
            if (!match.Success || !int.TryParse(match.Groups["pon"].Value, out var pon)) continue;
            int? onu = match.Groups["onu"].Success && int.TryParse(match.Groups["onu"].Value, out var o) ? o : null;
            map[item.Variable.Id.ToNumerical()[^1]] = (pon, onu);
        }
        context.Interfaces = map;
        return true;
    }

    private static void FinishRow(MappingScope scope, RowData row)
    {
        if (scope != MappingScope.Onu) return;
        // Composite indexes: mapped PonIndex/OnuIndex columns take precedence over the index arcs.
        if (row.Values.TryGetValue("PonIndex", out var pon) && pon.Number is { } p) row.PonIndex = (int)p;
        if (row.Values.TryGetValue("OnuIndex", out var onu) && onu.Number is { } o) row.OnuIndex = (int)o;
        if (row.Values.TryGetValue("SerialNumber", out var serial)) row.SerialNumber = serial.Text;
    }

    private IList<Variable> GetWithRetry(ObjectIdentifier oid, Context context, CancellationToken token)
    {
        for (var attempt = 0; ; attempt++)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                context.Requests++;
                return _transport.Get(oid);
            }
            catch (Exception ex) when (IsTransient(ex) && attempt < _walkSettings.Retries) { }
        }
    }

    private IEnumerable<OidMapping> Enabled(MappingScope scope) => _mappings.Where(m => m.Enabled && m.Scope == scope);

    private static bool IsTransient(Exception ex) =>
        ex is Lextm.SharpSnmpLib.Messaging.TimeoutException or SocketException;
}
