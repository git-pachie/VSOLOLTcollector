using System.Net;
using Lextm.SharpSnmpLib;
using Lextm.SharpSnmpLib.Messaging;

namespace VSOL.SNMP.Infrastructure.Snmp;

/// <summary>Read-only SNMP operations. Abstracted so the walker can be tested without a device.</summary>
public interface ISnmpTransport
{
    IList<Variable> Get(ObjectIdentifier oid);
    /// <summary>One GET request for several OIDs.</summary>
    IList<Variable> GetMany(IList<ObjectIdentifier> oids);
    IList<Variable> GetBulk(ObjectIdentifier start, int maxRepetitions);
}

/// <summary>The agent answered with a non-zero error-status (for example tooBig or genErr).</summary>
public sealed class SnmpAgentErrorException(ErrorCode code, int errorIndex)
    : Exception($"Agent returned error-status {code} (index {errorIndex}).")
{
    public ErrorCode Code { get; } = code;
    public int ErrorIndex { get; } = errorIndex;
}

/// <summary>
/// The response arrived but could not be decoded, for example an IpAddress value that is not 4 or 16 bytes.
/// One bad value makes the whole response unreadable, so smaller requests can still succeed.
/// </summary>
public sealed class SnmpDecodeException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>SNMP v2c transport using SharpSnmpLib. GET and GETBULK only; no SET is exposed.</summary>
public sealed class SnmpV2cTransport(IPEndPoint endpoint, string community, int timeoutMs) : ISnmpTransport
{
    private readonly OctetString _community = new(community);

    public IList<Variable> Get(ObjectIdentifier oid) => Translate(() =>
        Messenger.Get(VersionCode.V2, endpoint, _community, new List<Variable> { new(oid) }, timeoutMs));

    public IList<Variable> GetMany(IList<ObjectIdentifier> oids) => Translate(() =>
        Messenger.Get(VersionCode.V2, endpoint, _community, oids.Select(o => new Variable(o)).ToList(), timeoutMs));

    public IList<Variable> GetBulk(ObjectIdentifier start, int maxRepetitions) => Translate(() =>
    {
        var request = new GetBulkRequestMessage(
            Messenger.NextRequestId, VersionCode.V2, _community, 0, maxRepetitions,
            new List<Variable> { new(start) });
        var pdu = request.GetResponse(timeoutMs, endpoint).Pdu();
        var status = pdu.ErrorStatus.ToInt32();
        if (status != 0) throw new SnmpAgentErrorException((ErrorCode)status, pdu.ErrorIndex.ToInt32());
        return pdu.Variables;
    });

    // SharpSnmpLib exception messages can include the full message (with community), so they are
    // translated into exceptions that carry only the error code or the decode reason.
    private static IList<Variable> Translate(Func<IList<Variable>> call)
    {
        try { return call(); }
        catch (Lextm.SharpSnmpLib.Messaging.TimeoutException) { throw; }
        catch (ErrorException ex)
        {
            var pdu = ex.Body?.Pdu();
            var code = pdu is null ? ErrorCode.GenError : (ErrorCode)pdu.ErrorStatus.ToInt32();
            throw new SnmpAgentErrorException(code, pdu?.ErrorIndex.ToInt32() ?? 0);
        }
        catch (SnmpException ex)
        {
            throw new SnmpDecodeException($"Response could not be decoded: {ex.InnerException?.Message ?? "unknown reason"}");
        }
    }
}
