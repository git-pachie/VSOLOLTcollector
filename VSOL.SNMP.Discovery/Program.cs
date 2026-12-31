using System.Globalization;
using System.Net;
using Lextm.SharpSnmpLib;
using Microsoft.Extensions.Configuration;
using VSOL.SNMP.Discovery;
using VSOL.SNMP.Discovery.Results;
using VSOL.SNMP.Infrastructure.Snmp;

// Configuration: appsettings.json, then user-secrets, then environment variables prefixed VSOL_
// (for example VSOL_Snmp__Community). Later sources override earlier ones.
var config = new ConfigurationBuilder()
    .SetBasePath(AppContext.BaseDirectory)
    .AddJsonFile("appsettings.json", optional: true)
    .AddUserSecrets(typeof(DiscoverySettings).Assembly, optional: true)
    .AddEnvironmentVariables("VSOL_")
    .Build();
var settings = config.GetSection("Snmp").Get<DiscoverySettings>() ?? new DiscoverySettings();
var settingErrors = settings.Validate();
if (settingErrors.Count > 0)
{
    Console.WriteLine("Invalid configuration:");
    foreach (var error in settingErrors) Console.WriteLine($"  {error}");
    Environment.ExitCode = 2;
    return;
}

Console.WriteLine("VSOL SNMP Discovery (read-only, SNMP v2c)");
Console.Write($"OLT IP [{settings.TargetIp}]: ");
var input = Console.ReadLine();
if (!IPAddress.TryParse(string.IsNullOrWhiteSpace(input) ? settings.TargetIp : input.Trim(), out var ip))
{
    Console.WriteLine("Invalid IP address.");
    return;
}

string community;
if (!string.IsNullOrWhiteSpace(settings.Community))
{
    community = settings.Community;
    Console.WriteLine("Read-only SNMP community: (from user-secrets/environment)");
}
else
{
    Console.Write("Read-only SNMP community: ");
    community = ReadSecret();
    Console.WriteLine();
}
if (string.IsNullOrWhiteSpace(community)) { Console.WriteLine("Community required."); return; }

var endpoint = new IPEndPoint(ip, settings.Port);
var sourceIp = ip.ToString();
var transport = new SnmpV2cTransport(endpoint, community, settings.TimeoutMs);
var walker = new SnmpWalker(transport, settings.ToWalkSettings());
var resultsFolder = settings.GetResultsFolder();
var session = new List<OidRecord>();
CancellationTokenSource? activeWalk = null;

// Ctrl+C stops the running walk and keeps partial results. Outside a walk it exits as usual.
Console.CancelKeyPress += (_, e) =>
{
    var walk = activeWalk;
    if (walk is null) return;
    e.Cancel = true;
    walk.Cancel();
};

while (true)
{
    Console.WriteLine();
    Console.WriteLine($"Target {endpoint} | session results: {session.Count}");
    Console.WriteLine("1. Test SNMP Connection");
    Console.WriteLine("2. Get OLT System Information");
    Console.WriteLine("3. Standard OID Walk");
    Console.WriteLine("4. VSOL Vendor OID Walk");
    Console.WriteLine("5. Full SNMP Walk");
    Console.WriteLine("6. Export Results to CSV");
    Console.WriteLine("7. Search Discovered OIDs");
    Console.WriteLine("0. Exit");
    Console.Write("Select: ");
    var choice = Console.ReadLine();
    if (choice is null) break; // end of redirected input

    switch (choice.Trim())
    {
        case "1": TestConnection(); break;
        case "2": GetSystemInformation(); break;
        case "3": StandardWalk(); break;
        case "4": RunWalk("1.3.6.1.4.1.37950", "VsolEnterprise"); break;
        case "5": FullWalk(); break;
        case "6": ExportSession(); break;
        case "7": Search(); break;
        case "0": return;
        default: Console.WriteLine("Unknown option."); break;
    }
}

void TestConnection()
{
    var fields = new (string Name, string Oid)[]
    {
        ("System Description", "1.3.6.1.2.1.1.1.0"),
        ("System Object ID", "1.3.6.1.2.1.1.2.0"),
        ("System Uptime", "1.3.6.1.2.1.1.3.0"),
        ("System Name", "1.3.6.1.2.1.1.5.0")
    };
    var lines = new List<string> { $"UTC: {DateTime.UtcNow:O}", $"Target: {endpoint} (SNMP v2c)" };
    var responses = 0;
    foreach (var field in fields)
    {
        string line;
        try
        {
            var result = transport.Get(new ObjectIdentifier(field.Oid));
            if (result.Count == 0) line = $"{field.Name}: Empty response";
            else
            {
                responses++;
                line = $"{field.Name} ({field.Oid}): {result[0].Data} [Type: {result[0].Data.TypeCode}]";
            }
        }
        catch (Exception ex) { line = $"{field.Name}: ERROR ({ex.GetType().Name})"; }
        lines.Add(line);
        Console.WriteLine(line);
    }
    var summary = $"SNMP responses: {responses}/{fields.Length}. Review returned values for unsupported OIDs.";
    Console.WriteLine(summary);
    lines.Add(summary);
    try
    {
        Directory.CreateDirectory(resultsFolder);
        var file = Path.Combine(resultsFolder, $"Connectivity-{DateTime.UtcNow:yyyyMMdd-HHmmssfff}.txt");
        File.WriteAllLines(file, lines);
        Console.WriteLine($"Results saved: {file}");
    }
    catch (Exception ex) { Console.WriteLine($"Unable to save results: {ex.GetType().Name}"); }
    Environment.ExitCode = responses == 0 ? 1 : 0;
}

void GetSystemInformation()
{
    var fields = new (string Name, string Oid)[]
    {
        ("sysDescr", "1.3.6.1.2.1.1.1.0"),
        ("sysObjectID", "1.3.6.1.2.1.1.2.0"),
        ("sysUpTime", "1.3.6.1.2.1.1.3.0"),
        ("sysContact", "1.3.6.1.2.1.1.4.0"),
        ("sysName", "1.3.6.1.2.1.1.5.0"),
        ("sysLocation", "1.3.6.1.2.1.1.6.0"),
        ("sysServices", "1.3.6.1.2.1.1.7.0"),
        // HOST-RESOURCES-MIB uptime, to compare with sysUpTime (agent uptime) for the uptime discrepancy.
        ("hrSystemUptime", "1.3.6.1.2.1.25.1.1.0")
    };
    foreach (var field in fields)
    {
        try
        {
            var result = transport.Get(new ObjectIdentifier(field.Oid));
            if (result.Count == 0) { Console.WriteLine($"{field.Name}: Empty response"); continue; }
            var data = result[0].Data;
            if (data.TypeCode is SnmpType.NoSuchObject or SnmpType.NoSuchInstance)
            {
                Console.WriteLine($"{field.Name} ({field.Oid}): not supported [{data.TypeCode}]");
                continue;
            }
            var display = data is TimeTicks ticks
                ? $"{ticks.ToUInt32().ToString(CultureInfo.InvariantCulture)} ticks (= {ticks.ToTimeSpan():d\\.hh\\:mm\\:ss})"
                : data.ToString();
            Console.WriteLine($"{field.Name} ({field.Oid}): {display} [{data.TypeCode}]");
            session.Add(OidRecord.From(result[0], "SystemInfo", sourceIp, DateTime.UtcNow));
        }
        catch (Exception ex) { Console.WriteLine($"{field.Name}: ERROR ({ex.GetType().Name})"); }
    }
}

void StandardWalk()
{
    Console.WriteLine("a. System group  (1.3.6.1.2.1.1)");
    Console.WriteLine("b. Standard MIB-2 (1.3.6.1.2.1)");
    Console.Write("Select [a]: ");
    var sub = (Console.ReadLine() ?? "").Trim().ToLowerInvariant();
    if (sub is "" or "a") RunWalk("1.3.6.1.2.1.1", "StandardSystem");
    else if (sub == "b") RunWalk("1.3.6.1.2.1", "StandardMib2");
    else Console.WriteLine("Unknown option.");
}

void FullWalk()
{
    Console.WriteLine("A full walk reads every OID the agent exposes. It can take a long time and adds CPU load on the OLT.");
    Console.Write("Continue? (y/N): ");
    if ((Console.ReadLine() ?? "").Trim().Equals("y", StringComparison.OrdinalIgnoreCase))
        RunWalk("1.3.6.1", "Full");
}

void RunWalk(string root, string category)
{
    Console.WriteLine($"Walking {root} ({category}). Limits: {settings.MaxResults} results, {settings.MaxDurationSeconds}s, " +
                      $"timeout {settings.TimeoutMs}ms, retries {settings.Retries}, repetitions {settings.MaxRepetitions}.");
    Console.WriteLine("Press Ctrl+C to stop. Results collected so far are kept.");

    using var cts = new CancellationTokenSource();
    activeWalk = cts;
    WalkResult result;
    try
    {
        result = walker.Walk(root, cts.Token, p =>
            Console.Write($"\r  {p.Count} OIDs | {p.Requests} requests | {p.Elapsed:hh\\:mm\\:ss} | {Shorten(p.LastOid, 50),-50}"));
    }
    finally { activeWalk = null; }
    Console.WriteLine();

    var records = result.Items.Select(i => OidRecord.From(i.Variable, category, sourceIp, i.CollectedAtUtc)).ToList();
    session.AddRange(records);

    Console.WriteLine($"Stopped: {result.StopReason}{(result.Completed ? " (complete)" : " (partial)")}");
    if (result.Detail is not null) Console.WriteLine($"Detail: {result.Detail}");
    Console.WriteLine($"OIDs: {records.Count} | requests: {result.Requests} | retries: {result.Retries} | " +
                      $"skipped noSuch values: {result.SkippedExceptionValues} | elapsed: {result.Elapsed:hh\\:mm\\:ss}");
    foreach (var range in result.SkippedRanges)
        Console.WriteLine($"Skipped undecodable value: {range}");
    if (result.FinalMaxRepetitions != settings.MaxRepetitions)
        Console.WriteLine($"Agent reported tooBig; repetitions reduced to {result.FinalMaxRepetitions}.");
    if (records.Count == 0)
    {
        Console.WriteLine(result.Completed
            ? "No OIDs returned under this root (unsupported or empty subtree)."
            : "No OIDs collected before the walk stopped.");
        return;
    }
    SaveCsv(records, $"Walk-{category}");
}

void ExportSession()
{
    if (session.Count == 0) { Console.WriteLine("No results yet. Run option 2 or a walk first."); return; }
    SaveCsv(session, "Export-All");
}

void SaveCsv(IReadOnlyCollection<OidRecord> records, string prefix)
{
    try
    {
        var path = CsvExporter.BuildPath(resultsFolder, prefix);
        CsvExporter.Write(path, records);
        Console.WriteLine($"CSV saved ({records.Count} rows): {path}");
    }
    catch (Exception ex) { Console.WriteLine($"Unable to save CSV: {ex.GetType().Name}: {ex.Message}"); }
}

void Search()
{
    if (session.Count == 0) { Console.WriteLine("No results yet. Run a walk first."); return; }
    Console.Write("Search (OID prefix such as 1.3.6.1.4.1.37950, or text): ");
    var term = Console.ReadLine() ?? "";
    var matches = OidSearch.Find(session, term).ToList();
    const int maxShown = 100;
    foreach (var m in matches.Take(maxShown))
        Console.WriteLine($"{m.Oid} = {Shorten(m.RawValue, 60)} [{m.DataType}]{(m.RawHex.Length > 0 ? $" hex {Shorten(m.RawHex, 40)}" : "")} ({m.WalkCategory})");
    Console.WriteLine(matches.Count > maxShown
        ? $"{matches.Count} matches, first {maxShown} shown. Export to CSV for the full list."
        : $"{matches.Count} matches.");
}

static string Shorten(string? value, int max) =>
    value is null ? "" : value.Length <= max ? value : value[..(max - 3)] + "...";

static string ReadSecret()
{
    if (Console.IsInputRedirected) return Console.ReadLine() ?? "";
    var value = new System.Text.StringBuilder();
    while (true)
    {
        var key = Console.ReadKey(true);
        if (key.Key == ConsoleKey.Enter) return value.ToString();
        if (key.Key == ConsoleKey.Backspace) { if (value.Length > 0) value.Length--; }
        else if (!char.IsControl(key.KeyChar)) value.Append(key.KeyChar);
    }
}
