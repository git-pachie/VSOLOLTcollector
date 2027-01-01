using System.Net;
using Microsoft.Extensions.Options;
using Serilog;
using VSOL.SNMP.Core;
using VSOL.SNMP.Core.Mapping;
using VSOL.SNMP.Core.Notifications;
using VSOL.SNMP.Core.Polling;
using VSOL.SNMP.Infrastructure.Email;
using VSOL.SNMP.Infrastructure.Snmp;
using VSOL.SNMP.Infrastructure.Sql;
using VSOL.SNMP.Worker;

// One process polls every OLT in "SNMPDevices" (or the single "Snmp"/"Polling" OLT of older configurations).
// Content root is the executable's folder so appsettings.json is found whatever the working directory is.
var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { Args = args, ContentRootPath = AppContext.BaseDirectory });
builder.Configuration.AddEnvironmentVariables("VSOL_");

var (devices, deviceErrors) = DeviceConfiguration.Load(builder.Configuration);

// One daily log file (30 kept). With a single device it is named after that device, as before; with several,
// Logging:FileName (default "vsol-snmp-collector"). Each line carries the device's instance name.
var logName = devices.Count == 1 && devices[0].Polling.InstanceName.Length > 0
    ? devices[0].Polling.InstanceName
    : builder.Configuration["Logging:FileName"] is { Length: > 0 } configuredName ? configuredName : "vsol-snmp-collector";
var logFolder = builder.Configuration["Logging:Folder"] is { Length: > 0 } folder ? folder : Path.Combine(AppContext.BaseDirectory, "logs");
var logFile = Path.Combine(logFolder, string.Concat(logName.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_')) + "-.log");

// Structured logs to console and file. Levels come from "Serilog:MinimumLevel".
Log.Logger = new LoggerConfiguration()
    .ReadFrom.Configuration(builder.Configuration)
    .Enrich.FromLogContext()
    .Enrich.WithProperty("Instance", logName)
    .WriteTo.Console(outputTemplate: "[{Timestamp:HH:mm:ss} {Level:u3}] {Message:lj}{NewLine}{Exception}")
    .WriteTo.File(logFile, rollingInterval: RollingInterval.Day, retainedFileCountLimit: 30,
        outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] [{Instance}] {SourceContext}: {Message:lj}{NewLine}{Exception}")
    .CreateLogger();
builder.Services.AddSerilog();

builder.Services.AddWindowsService(options => options.ServiceName = "VSOL SNMP Collector");

builder.Services.AddOptions<RetentionOptions>().Bind(builder.Configuration.GetSection(RetentionOptions.Section));
builder.Services.AddOptions<AlertOptions>().Bind(builder.Configuration.GetSection(AlertOptions.Section));
builder.Services.AddOptions<NotificationOptions>().Bind(builder.Configuration.GetSection(NotificationOptions.Section));

// "--test-email": send one test e-mail with the configured SMTP settings and exit (0 = sent).
var testEmail = args.Contains("--test-email", StringComparer.OrdinalIgnoreCase);
var notifications = builder.Configuration.GetSection(NotificationOptions.Section).Get<NotificationOptions>() ?? new NotificationOptions();
var smtp = builder.Configuration.GetSection(SmtpEmailOptions.Section).Get<SmtpEmailOptions>() ?? new SmtpEmailOptions();
var alerts = builder.Configuration.GetSection(AlertOptions.Section).Get<AlertOptions>() ?? new AlertOptions();

var mappings = builder.Configuration.GetSection("OidMappings").Get<List<OidMapping>>() ?? [];
var connectionString = builder.Configuration.GetConnectionString("SnmpDb");

// Fail fast on configuration errors; messages never include secret values.
var startupErrors = new List<string>(deviceErrors);
startupErrors.AddRange(builder.Configuration.GetSection(RetentionOptions.Section).Get<RetentionOptions>()?.Validate() ?? []);
startupErrors.AddRange(OidMappingValidator.Validate(mappings));
if (!mappings.Any(m => m.Enabled && m.Scope == MappingScope.Olt))
    startupErrors.Add("OidMappings: at least one enabled Olt mapping is required (it is also used to detect reachability).");
if (string.IsNullOrWhiteSpace(connectionString)) startupErrors.Add("ConnectionStrings:SnmpDb is not set (appsettings.Production.json, user-secrets or environment variable).");
else
{
    try { _ = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(connectionString); }
    catch (ArgumentException) { startupErrors.Add("ConnectionStrings:SnmpDb is not a valid SQL Server connection string."); }
}
if (notifications.Enabled || testEmail)
{
    startupErrors.AddRange(notifications.Validate());
    startupErrors.AddRange(smtp.Validate());
}
// The shipped appsettings.Production.json has "<...>" placeholders; refuse to run with any still in place.
startupErrors.AddRange(PlaceholderCheck.Find(builder.Configuration, devices, notifications.Enabled || testEmail));
if (startupErrors.Count > 0)
{
    foreach (var error in startupErrors) Log.Error("Configuration error: {Error}", error);
    await Log.CloseAndFlushAsync();
    Environment.ExitCode = 2;
    return;
}

var deviceList = string.Join(", ", devices.Select(d => $"{d.Name} {d.Snmp.TargetIp}"));

// "--validate": configuration is valid; also test the database and every OLT, then exit (0 = all OK, 3 = a check failed).
if (args.Contains("--validate", StringComparer.OrdinalIgnoreCase))
{
    var failed = 0;
    foreach (var device in devices)
    {
        var problems = await StartupChecks.RunAsync(connectionString!, device.Snmp, Log.Logger.ForContext("Instance", device.Polling.InstanceName));
        foreach (var problem in problems) Log.Error("Check failed for {Device}: {Problem}", device.Name, problem);
        if (problems.Count == 0) Log.Information("Configuration OK for {Device} ({Instance})", device.Name, device.Polling.InstanceName);
        else failed++;
    }
    Log.Information("Checked {Count} devices: {Ok} OK, {Failed} failed", devices.Count, devices.Count - failed, failed);
    Environment.ExitCode = failed == 0 ? 0 : 3;
    await Log.CloseAndFlushAsync();
    return;
}

if (testEmail)
{
    try
    {
        var label = devices.Count == 1 ? devices[0].Polling.InstanceName : "VSOL SNMP Collector";
        var message = NotificationComposer.ComposeTest(notifications.SubjectPrefix, label, deviceList, DateTime.UtcNow, TimeZoneInfo.Local);
        await new SmtpEmailSender(smtp).SendAsync(message, notifications.Recipients, CancellationToken.None);
        Log.Information("Test e-mail sent to {Recipients} via {Host}:{Port}", string.Join(", ", notifications.Recipients), smtp.Host, smtp.Port);
    }
    catch (Exception ex)
    {
        Log.Error(ex, "Test e-mail failed via {Host}:{Port}", smtp.Host, smtp.Port);
        Environment.ExitCode = 1;
    }
    await Log.CloseAndFlushAsync();
    return;
}

Log.Information("Collector starting for {Count} devices: {Devices}", devices.Count, deviceList);

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<IReadOnlyList<OidMapping>>(mappings);
var repository = new SqlSnmpRepository(connectionString!);
builder.Services.AddSingleton<ISnmpRepository>(repository);
builder.Services.AddSingleton<INotificationRepository>(repository);

// One transport, collector, coordinator and polling loop per device. They share the database, mappings and alerts.
foreach (var device in devices)
{
    builder.Services.AddSingleton<IHostedService>(sp =>
    {
        var transport = new SnmpV2cTransport(new IPEndPoint(IPAddress.Parse(device.Snmp.TargetIp), device.Snmp.Port), device.Snmp.Community!, device.Snmp.TimeoutMs);
        var collector = new SnmpOltCollector(transport, device.Snmp.ToWalkSettings(), mappings, device.Polling);
        var coordinator = new PollingCoordinator(collector, sp.GetRequiredService<ISnmpRepository>(), device.Polling, alerts, mappings,
            device.Snmp.TargetIp, sp.GetRequiredService<TimeProvider>(), sp.GetRequiredService<ILogger<PollingCoordinator>>());
        return new PollingWorker(coordinator, device.Polling, sp.GetRequiredService<ILogger<PollingWorker>>());
    });
}
builder.Services.AddHostedService<RetentionWorker>();

if (notifications.Enabled)
{
    builder.Services.AddSingleton<IEmailSender>(new SmtpEmailSender(smtp));
    builder.Services.AddSingleton<IReadOnlyList<NotificationDispatcher>>(sp => devices.Select(device => new NotificationDispatcher(
        sp.GetRequiredService<ISnmpRepository>(),
        sp.GetRequiredService<INotificationRepository>(),
        sp.GetRequiredService<IEmailSender>(),
        sp.GetRequiredService<IOptions<NotificationOptions>>().Value,
        device.Polling.InstanceName,
        device.Snmp.TargetIp,
        sp.GetRequiredService<TimeProvider>(),
        TimeZoneInfo.Local,
        sp.GetRequiredService<ILogger<NotificationDispatcher>>())).ToList());
    builder.Services.AddHostedService<NotificationWorker>();
}
else
{
    Log.Information("E-mail notifications are off (Notifications:Enabled = false); alert events are still queued in SnmpNotifications");
}

try
{
    await builder.Build().RunAsync();
}
catch (Exception ex)
{
    Log.Fatal(ex, "Collector stopped unexpectedly");
    Environment.ExitCode = 1;
}
finally
{
    await Log.CloseAndFlushAsync();
}
