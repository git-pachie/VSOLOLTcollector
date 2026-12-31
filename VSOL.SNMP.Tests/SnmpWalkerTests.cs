using System.Net.Sockets;
using Lextm.SharpSnmpLib;
using VSOL.SNMP.Infrastructure.Snmp;

namespace VSOL.SNMP.Tests;

public class SnmpWalkerTests
{
    private static readonly WalkSettings Defaults = new(Retries: 2, MaxRepetitions: 3, MaxResults: 1000, MaxDuration: TimeSpan.FromMinutes(1));

    private static FakeTransport Agent() => new(
        ("1.3.6.1.2.1.1.1.0", new OctetString("V1600GT")),
        ("1.3.6.1.2.1.1.3.0", new TimeTicks(100)),
        ("1.3.6.1.2.1.1.5.0", new OctetString("gpon-olt_2GPON")),
        ("1.3.6.1.2.1.2.1.0", new Integer32(6)),
        ("1.3.6.1.2.1.11.1.0", new Counter32(5)),
        ("1.3.6.1.4.1.37950.1.1.1.0", new Integer32(1)),
        ("1.3.6.1.4.1.37950.1.1.2.0", new Integer32(2)));

    private static string[] Oids(WalkResult r) => r.Items.Select(i => i.Variable.Id.ToString()).ToArray();

    [Fact]
    public void Stops_at_subtree_boundary_without_including_sibling_branches()
    {
        // 1.3.6.1.2.1.11 is numerically after 1.3.6.1.2.1.1 but is not inside it.
        var result = new SnmpWalker(Agent(), Defaults).Walk("1.3.6.1.2.1.1");

        Assert.Equal(WalkStopReason.EndOfSubtree, result.StopReason);
        Assert.True(result.Completed);
        Assert.Equal(["1.3.6.1.2.1.1.1.0", "1.3.6.1.2.1.1.3.0", "1.3.6.1.2.1.1.5.0"], Oids(result));
    }

    [Fact]
    public void Stops_on_end_of_mib_view()
    {
        var result = new SnmpWalker(Agent(), Defaults).Walk("1.3.6.1.4.1.37950");

        Assert.Equal(WalkStopReason.EndOfMibView, result.StopReason);
        Assert.Equal(2, result.Items.Count);
    }

    [Fact]
    public void Full_walk_returns_every_oid_in_order()
    {
        var result = new SnmpWalker(Agent(), Defaults).Walk("1.3.6.1");

        Assert.Equal(7, result.Items.Count);
        Assert.True(result.Completed);
    }

    [Fact]
    public void Unsupported_root_returns_no_results()
    {
        var result = new SnmpWalker(Agent(), Defaults).Walk("1.3.6.1.2.1.25");

        Assert.Empty(result.Items);
        Assert.Equal(WalkStopReason.EndOfSubtree, result.StopReason);
    }

    [Fact]
    public void Respects_max_results()
    {
        var result = new SnmpWalker(Agent(), Defaults with { MaxResults = 4 }).Walk("1.3.6.1");

        Assert.Equal(WalkStopReason.MaxResults, result.StopReason);
        Assert.Equal(4, result.Items.Count);
        Assert.False(result.Completed);
    }

    [Fact]
    public void Detects_non_increasing_oid_and_keeps_partial_results()
    {
        var agent = Agent();
        var calls = 0;
        agent.Override = _ => ++calls == 2
            ? [new Variable(new ObjectIdentifier("1.3.6.1.2.1.1.1.0"), new Integer32(0))]
            : null;

        var result = new SnmpWalker(agent, Defaults).Walk("1.3.6.1");

        Assert.Equal(WalkStopReason.NonIncreasingOid, result.StopReason);
        Assert.Equal(3, result.Items.Count);
        Assert.Contains("1.3.6.1.2.1.1.1.0", result.Detail);
    }

    [Fact]
    public void Retries_transient_failures_then_continues()
    {
        var agent = Agent();
        agent.BeforeGetBulk = call => { if (call is 2 or 3) throw new SocketException(); };

        var result = new SnmpWalker(agent, Defaults).Walk("1.3.6.1");

        Assert.True(result.Completed);
        Assert.Equal(7, result.Items.Count);
        Assert.Equal(2, result.Retries);
    }

    [Fact]
    public void Gives_up_after_retries_and_keeps_partial_results()
    {
        var agent = Agent();
        agent.BeforeGetBulk = call => { if (call >= 2) throw new SocketException(); };

        var result = new SnmpWalker(agent, Defaults).Walk("1.3.6.1");

        Assert.Equal(WalkStopReason.TransportError, result.StopReason);
        Assert.Equal(3, result.Items.Count);
        Assert.Equal(2, result.Retries);
        Assert.Equal(4, result.Requests); // 1 success + 1 attempt + 2 retries
    }

    [Fact]
    public void Halves_repetitions_when_agent_reports_too_big()
    {
        var agent = Agent();
        agent.BeforeGetBulk = call => { if (call == 1) throw new SnmpAgentErrorException(ErrorCode.TooBig, 0); };

        var result = new SnmpWalker(agent, Defaults with { MaxRepetitions = 4 }).Walk("1.3.6.1");

        Assert.True(result.Completed);
        Assert.Equal(7, result.Items.Count);
        Assert.Equal([4, 2], agent.RequestedRepetitions.Take(2));
        Assert.Equal(2, result.FinalMaxRepetitions);
        Assert.Equal(0, result.Retries);
    }

    [Fact]
    public void Other_agent_errors_stop_the_walk()
    {
        var agent = Agent();
        agent.BeforeGetBulk = call => { if (call == 2) throw new SnmpAgentErrorException(ErrorCode.GenError, 1); };

        var result = new SnmpWalker(agent, Defaults).Walk("1.3.6.1");

        Assert.Equal(WalkStopReason.AgentError, result.StopReason);
        Assert.Equal(3, result.Items.Count);
    }

    [Fact]
    public void Cancellation_returns_results_collected_so_far()
    {
        using var cts = new CancellationTokenSource();
        var result = new SnmpWalker(Agent(), Defaults).Walk("1.3.6.1", cts.Token, _ => cts.Cancel());

        Assert.Equal(WalkStopReason.Cancelled, result.StopReason);
        Assert.Equal(3, result.Items.Count);
    }

    [Fact]
    public void Stops_at_max_duration()
    {
        var agent = Agent();
        agent.BeforeGetBulk = _ => Thread.Sleep(30);

        var result = new SnmpWalker(agent, Defaults with { MaxRepetitions = 1, MaxDuration = TimeSpan.FromMilliseconds(50) }).Walk("1.3.6.1");

        Assert.Equal(WalkStopReason.MaxDuration, result.StopReason);
        Assert.InRange(result.Items.Count, 1, 6);
    }

    [Fact]
    public void Skips_no_such_values_but_counts_them()
    {
        var agent = new FakeTransport(
            ("1.3.6.1.4.1.37950.1.0", new Integer32(1)),
            ("1.3.6.1.4.1.37950.2.0", new NoSuchInstance()),
            ("1.3.6.1.4.1.37950.3.0", new Integer32(3)));

        var result = new SnmpWalker(agent, Defaults).Walk("1.3.6.1.4.1.37950");

        Assert.Equal(2, result.Items.Count);
        Assert.Equal(1, result.SkippedExceptionValues);
    }

    private static FakeTransport AgentWithBadValue()
    {
        // Mirrors the V1600GT: one value (here 37950.1.3.0) makes any response containing it undecodable.
        var agent = new FakeTransport(
            ("1.3.6.1.4.1.37950.1.1.0", new Integer32(1)),
            ("1.3.6.1.4.1.37950.1.2.0", new Integer32(2)),
            ("1.3.6.1.4.1.37950.1.3.0", new Integer32(3)),
            ("1.3.6.1.4.1.37950.2.1.0", new Integer32(4)),
            ("1.3.6.1.4.1.37950.2.2.0", new Integer32(5)));
        agent.Undecodable.Add("1.3.6.1.4.1.37950.1.3.0");
        return agent;
    }

    [Fact]
    public void Undecodable_value_halves_batch_then_steps_past_it_and_completes()
    {
        var result = new SnmpWalker(AgentWithBadValue(), Defaults).Walk("1.3.6.1.4.1.37950");

        Assert.True(result.Completed);
        Assert.Equal(["1.3.6.1.4.1.37950.1.1.0", "1.3.6.1.4.1.37950.1.2.0", "1.3.6.1.4.1.37950.2.1.0", "1.3.6.1.4.1.37950.2.2.0"], Oids(result));
        var range = Assert.Single(result.SkippedRanges);
        Assert.Contains("after 1.3.6.1.4.1.37950.1.2.0", range);
        Assert.Equal(0, result.Retries);
        Assert.Equal(3, result.FinalMaxRepetitions); // decode failures do not lower the baseline
    }

    [Fact]
    public void Undecodable_value_is_not_reported_as_retries()
    {
        var agent = AgentWithBadValue();
        var result = new SnmpWalker(agent, Defaults).Walk("1.3.6.1.4.1.37950");

        Assert.DoesNotContain(WalkStopReason.TransportError, new[] { result.StopReason });
        Assert.Contains(1, agent.RequestedRepetitions); // fell back to single-row requests
    }

    [Fact]
    public void Transport_error_detail_reports_actual_retries()
    {
        var agent = Agent();
        agent.BeforeGetBulk = call => { if (call >= 2) throw new SocketException(); };

        var result = new SnmpWalker(agent, Defaults with { Retries = 1 }).Walk("1.3.6.1");

        Assert.Equal("SocketException after 1 retries", result.Detail);
    }

    [Theory]
    [InlineData("1.3.6.1.2.1.1.1.0", "1.3.6.1.2.1.1", true)]
    [InlineData("1.3.6.1.2.1.11.1.0", "1.3.6.1.2.1.1", false)]
    [InlineData("1.3.6.1.2.1.1", "1.3.6.1.2.1.1", false)]
    public void IsInSubtree_matches_whole_arcs(string oid, string root, bool expected) =>
        Assert.Equal(expected, SnmpWalker.IsInSubtree(new ObjectIdentifier(oid).ToNumerical(), new ObjectIdentifier(root).ToNumerical()));
}
