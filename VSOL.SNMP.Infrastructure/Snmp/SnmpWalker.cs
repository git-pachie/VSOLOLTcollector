using System.Diagnostics;
using System.Net.Sockets;
using Lextm.SharpSnmpLib;

namespace VSOL.SNMP.Infrastructure.Snmp;

public sealed record WalkSettings(int Retries, int MaxRepetitions, int MaxResults, TimeSpan MaxDuration);

public enum WalkStopReason
{
    EndOfSubtree,
    EndOfMibView,
    MaxResults,
    MaxDuration,
    Cancelled,
    NonIncreasingOid,
    AgentError,
    TransportError,
    EmptyResponse,
    UndecodableValue
}

public sealed record WalkedVariable(Variable Variable, DateTime CollectedAtUtc);

public sealed record WalkProgress(int Count, int Requests, TimeSpan Elapsed, string? LastOid);

public sealed record WalkResult(
    string RootOid,
    IReadOnlyList<WalkedVariable> Items,
    WalkStopReason StopReason,
    string? Detail,
    int Requests,
    int Retries,
    int SkippedExceptionValues,
    int FinalMaxRepetitions,
    TimeSpan Elapsed,
    IReadOnlyList<string> SkippedRanges)
{
    /// <summary>True when the walk reached a natural end rather than a limit, cancellation or failure.</summary>
    public bool Completed => StopReason is WalkStopReason.EndOfSubtree or WalkStopReason.EndOfMibView;
}

/// <summary>
/// Read-only GETBULK subtree walk with limits on results, duration, retries and repetitions.
/// Results gathered before any stop condition or failure are always returned.
/// </summary>
public sealed class SnmpWalker(ISnmpTransport transport, WalkSettings settings)
{
    public WalkResult Walk(string rootOid, CancellationToken cancellationToken = default, Action<WalkProgress>? progress = null)
    {
        var root = new ObjectIdentifier(rootOid);
        var rootNumbers = root.ToNumerical();
        var state = new State(settings.MaxRepetitions);
        var items = new List<WalkedVariable>();
        var skippedRanges = new List<string>();
        var stopwatch = Stopwatch.StartNew();
        var current = root;
        uint[]? last = null;
        string? lastText = null;
        int skipped = 0;
        WalkStopReason reason;
        string? detail = null;

        while (true)
        {
            if (cancellationToken.IsCancellationRequested) { reason = WalkStopReason.Cancelled; break; }
            if (stopwatch.Elapsed >= settings.MaxDuration) { reason = WalkStopReason.MaxDuration; break; }

            IList<Variable>? response = null;
            SnmpDecodeException? decodeFailure = null;
            WalkStopReason? failure = null;
            try
            {
                response = RequestWithRetry(current, state, cancellationToken);
            }
            catch (OperationCanceledException) { failure = WalkStopReason.Cancelled; }
            catch (SnmpAgentErrorException ex) { failure = WalkStopReason.AgentError; detail = ex.Message; }
            catch (SnmpDecodeException ex) { decodeFailure = ex; }
            catch (Exception ex) { failure = WalkStopReason.TransportError; detail = $"{ex.GetType().Name} after {state.LastAttemptRetries} retries"; }

            if (decodeFailure is not null)
            {
                // Even a single-row request cannot be decoded: the next OID holds a value the library rejects.
                // Step over it by moving to the next sibling, then the next parent branch, until a request decodes.
                try
                {
                    var skip = SkipUndecodable(current.ToNumerical(), rootNumbers, state, cancellationToken);
                    if (skip is null)
                    {
                        failure = WalkStopReason.UndecodableValue;
                        detail = $"{decodeFailure.Message} Could not step past the value after {current}.";
                    }
                    else
                    {
                        skippedRanges.Add($"after {current} up to {new ObjectIdentifier(skip.Value.Resume)} ({decodeFailure.Message})");
                        response = skip.Value.Response;
                    }
                }
                catch (OperationCanceledException) { failure = WalkStopReason.Cancelled; }
                catch (Exception ex) { failure = WalkStopReason.TransportError; detail = $"{ex.GetType().Name} while skipping an undecodable value"; }
            }

            if (failure is not null) { reason = failure.Value; break; }
            if (response is null) { reason = WalkStopReason.EmptyResponse; break; }

            if (response.Count == 0) { reason = WalkStopReason.EmptyResponse; break; }

            var collectedAt = DateTime.UtcNow;
            WalkStopReason? stop = null;
            foreach (var variable in response)
            {
                var numbers = variable.Id.ToNumerical();
                if (variable.Data.TypeCode == SnmpType.EndOfMibView) { stop = WalkStopReason.EndOfMibView; break; }
                if (!IsInSubtree(numbers, rootNumbers)) { stop = WalkStopReason.EndOfSubtree; break; }
                if (last is not null && Compare(numbers, last) <= 0)
                {
                    stop = WalkStopReason.NonIncreasingOid;
                    detail = $"Agent returned {variable.Id} after {lastText}.";
                    break;
                }

                last = numbers;
                lastText = variable.Id.ToString();
                if (variable.Data.TypeCode is SnmpType.NoSuchObject or SnmpType.NoSuchInstance) { skipped++; continue; }

                items.Add(new WalkedVariable(variable, collectedAt));
                if (items.Count >= settings.MaxResults) { stop = WalkStopReason.MaxResults; break; }
            }

            progress?.Invoke(new WalkProgress(items.Count, state.Requests, stopwatch.Elapsed, lastText));
            if (stop is not null) { reason = stop.Value; break; }
            if (last is null) { reason = WalkStopReason.EmptyResponse; break; }
            current = new ObjectIdentifier(last);
        }

        return new WalkResult(rootOid, items, reason, detail, state.Requests, state.Retries, skipped,
            state.Baseline, stopwatch.Elapsed, skippedRanges);
    }

    private sealed class State(int baseline)
    {
        /// <summary>Repetitions for normal requests; lowered permanently when the agent reports tooBig.</summary>
        public int Baseline = baseline;
        public int Requests;
        public int Retries;
        public int LastAttemptRetries;
    }

    private IList<Variable> RequestWithRetry(ObjectIdentifier start, State state, CancellationToken token)
    {
        var repetitions = state.Baseline;
        var attempt = 0;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                state.Requests++;
                state.LastAttemptRetries = attempt;
                return transport.GetBulk(start, repetitions);
            }
            catch (SnmpAgentErrorException ex) when (ex.Code == ErrorCode.TooBig && repetitions > 1)
            {
                // Response did not fit; ask for fewer rows from now on. Not counted as a retry.
                repetitions = Math.Max(1, repetitions / 2);
                state.Baseline = repetitions;
            }
            catch (SnmpDecodeException) when (repetitions > 1)
            {
                // A value in this batch cannot be decoded; a smaller batch may stop before it.
                // Only this position is affected, so the baseline stays unchanged.
                repetitions = Math.Max(1, repetitions / 2);
            }
            catch (Exception ex) when (IsTransient(ex) && attempt < settings.Retries)
            {
                attempt++;
                state.Retries++;
            }
        }
    }

    /// <summary>
    /// Tries resume points after <paramref name="position"/> from the closest outward: next sibling, then the
    /// next branch at each higher level. Returns the first decodable response, or null when none is inside the root.
    /// </summary>
    private (uint[] Resume, IList<Variable> Response)? SkipUndecodable(uint[] position, uint[] root, State state, CancellationToken token)
    {
        for (var length = position.Length; length > root.Length; length--)
        {
            var candidate = position[..length];
            if (candidate[^1] == uint.MaxValue) continue;
            candidate[^1]++;
            token.ThrowIfCancellationRequested();
            try
            {
                state.Requests++;
                return (candidate, transport.GetBulk(new ObjectIdentifier(candidate), 1));
            }
            catch (SnmpDecodeException) { }
        }
        return null;
    }

    private static bool IsTransient(Exception ex) =>
        ex is Lextm.SharpSnmpLib.Messaging.TimeoutException or SocketException;

    public static bool IsInSubtree(uint[] oid, uint[] root)
    {
        if (oid.Length <= root.Length) return false;
        for (var i = 0; i < root.Length; i++)
            if (oid[i] != root[i]) return false;
        return true;
    }

    public static int Compare(uint[] a, uint[] b)
    {
        var length = Math.Min(a.Length, b.Length);
        for (var i = 0; i < length; i++)
            if (a[i] != b[i]) return a[i].CompareTo(b[i]);
        return a.Length.CompareTo(b.Length);
    }
}
