using Lextm.SharpSnmpLib;
using VSOL.SNMP.Infrastructure.Snmp;

namespace VSOL.SNMP.Tests;

/// <summary>Simulated agent: returns the next OIDs in order and EndOfMibView past the last one.</summary>
internal sealed class FakeTransport : ISnmpTransport
{
    private readonly List<Variable> _ordered;

    public FakeTransport(params (string Oid, ISnmpData Data)[] values)
    {
        _ordered = values.Select(v => new Variable(new ObjectIdentifier(v.Oid), v.Data))
            .OrderBy(v => v.Id.ToNumerical(), Comparer<uint[]>.Create(SnmpWalker.Compare))
            .ToList();
    }

    public List<int> RequestedRepetitions { get; } = [];

    /// <summary>Called before each GetBulk with the 1-based call number; may throw to simulate failures.</summary>
    public Action<int>? BeforeGetBulk { get; set; }

    /// <summary>Overrides the normal response; used to simulate a misbehaving agent.</summary>
    public Func<ObjectIdentifier, IList<Variable>?>? Override { get; set; }

    public IList<Variable> Get(ObjectIdentifier oid) => GetMany([oid]);

    public int GetRequests { get; private set; }

    public IList<Variable> GetMany(IList<ObjectIdentifier> oids)
    {
        GetRequests++;
        if (oids.Any(o => Undecodable.Contains(o.ToString())))
            throw new SnmpDecodeException("Response could not be decoded: Bytes must contain 4 or 16 elements.");
        return oids.Select(oid => _ordered.FirstOrDefault(v => v.Id.Equals(oid)) ?? new Variable(oid, new NoSuchInstance())).ToList();
    }

    /// <summary>OID prefixes answered by GET but left out of walks, like the V1600GT's PON 2 ONU rows.</summary>
    public List<string> HiddenFromWalk { get; } = [];

    /// <summary>OIDs whose value the client cannot decode; any response containing one fails, as with the real OLT.</summary>
    public HashSet<string> Undecodable { get; } = [];

    public IList<Variable> GetBulk(ObjectIdentifier start, int maxRepetitions)
    {
        RequestedRepetitions.Add(maxRepetitions);
        BeforeGetBulk?.Invoke(RequestedRepetitions.Count);
        if (Override?.Invoke(start) is { } custom) return custom;

        var startNumbers = start.ToNumerical();
        var next = _ordered
            .Where(v => !HiddenFromWalk.Any(h => v.Id.ToString().Contains(h)))
            .Where(v => SnmpWalker.Compare(v.Id.ToNumerical(), startNumbers) > 0).Take(maxRepetitions).ToList();
        if (next.Any(v => Undecodable.Contains(v.Id.ToString())))
            throw new SnmpDecodeException("Response could not be decoded: Bytes must contain 4 or 16 elements.");
        while (next.Count < maxRepetitions)
            next.Add(new Variable(next.Count > 0 ? next[^1].Id : start, new EndOfMibView()));
        return next;
    }
}
