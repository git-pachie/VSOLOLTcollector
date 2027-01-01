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

// One process polls one OLT. Run separate instances (each with its own settings) for more OLTs.
// Content root is the executable's folder so appsettings.json is found whatever the working directory is.
var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { Args = args, ContentRootPath = AppContext.BaseDirectory });
builder.Configuration.AddEnvironmentVariables("VSOL_");

var instanceName = builder.Configuration["Polling:InstanceName"];
var logInstance = string.IsNullOrWhiteSpace(instanceName) ? "unset" : instanceName;
var logFolder = builder.Configuration["Logging:Folder"] is { Length: > 0 } folder ? folder : Path.Combine(AppContext.BaseDirectory, "logs");
var logFile = Path.Combine(logFolder, string.Concat(logInstance.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_')) + "-.log");

// Structured logs to console and a daily file per instance (30 files kept). Levels come from "Serilog:MinimumLevel".
Log.Logger = new LoggerConfiguration()
    .ReadFrom.Configuration(builder.Configuration)
    .Enrich.FromLogContext()
    .Enrich.WithProperty("Instance", logInstance)
    .WriteTo.Console(outputTemplate: "[{Timestamp:HH:mm:ss} {Level:u3}] {Message:lj}{NewLine}{Exception}")
    .WriteTo.File(logFile, rollingInterval: RollingInterval.Day, retainedFileCountLimit: 30,
        outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] [{Instance}] {SourceContext}: {Message:lj}{NewLine}{Exception}")
    .CreateLogger();
builder.Services.AddSerilog();

builder.Services.AddWindowsService(options => options.ServiceName = $"VSOL SNMP Collector ({instanceName})");

builder.Services.AddOptions<SnmpOptions>().Bind(builder.Configuration.GetSection(SnmpOptions.Section));
builder.Services.AddOptions<PollingOptions>().Bind(builder.Configuration.GetSection(PollingOptions.Section));
builder.Services.AddOptions<RetentionOptions>().Bind(builder.Configuration.GetSection(RetentionOptions.Section));
builder.Services.AddOptions<AlertOptions>().Bind(builder.Configuration.GetSection(AlertOptions.Section));
builder.Services.AddOptions<NotificationOptions>().Bind(builder.Configuration.GetSection(NotificationOptions.Section));

// "--test-email": send one test e-mail with the configured SMTP settings and exit (0 = sent).
var testEmail = args.Contains("--test-email", StringComparer.OrdinalIgnoreCase);
var notifications = builder.Configuration.GetSection(NotificationOptions.Section).Get<NotificationOptions>() ?? new NotificationOptions();
var smtp = builder.Configuration.GetSection(SmtpEmailOptions.Section).Get<SmtpEmailOptions>() ?? new SmtpEmailOptions();

var mappings = builder.Configuration.GetSection("OidMappings").Get<List<OidMapping>>() ?? [];
var connectionString = builder.Configuration.GetConnectionString("SnmpDb");

// Fail fast on configuration errors; messages never include secret values.
var startupErrors = new List<string>();
startupErrors.AddRange(builder.Configuration.GetSection(SnmpOptions.Section).Get<SnmpOptions>()?.Validate() ?? new SnmpOptions().Validate());
startupErrors.AddRange(builder.Configuration.GetSection(PollingOptions.Section).Get<PollingOptions>()?.Validate() ?? new PollingOptions().Validate());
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
startupErrors.AddRange(PlaceholderCheck.Find(builder.Configuration, notifications.Enabled || testEmail));
if (startupErrors.Count > 0)
{
    foreach (var error in startupErrors) Log.Error("Configuration error: {Error}", error);
    await Log.CloseAndFlushAsync();
    Environment.ExitCode = 2;
    return;
}

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<IReadOnlyList<OidMapping>>(mappings);
var managementIp = builder.Configuration.GetSection(SnmpOptions.Section).Get<SnmpOptions>()?.TargetIp ?? "";

// "--validate": configuration is valid; also test the database and the OLT, then exit (0 = all OK, 3 = a check failed).
if (args.Contains("--validate", StringComparer.OrdinalIgnoreCase))
{
    var problems = await StartupChecks.RunAsync(connectionString!, builder.Configuration.GetSection(SnmpOptions.Section).Get<SnmpOptions>()!, Log.Logger);
    foreach (var problem in problems) Log.Error("Check failed: {Problem}", problem);
    if (problems.Count == 0) Log.Information("Configuration OK for {Instance}", instanceName);
    Environment.ExitCode = problems.Count == 0 ? 0 : 3;
    await Log.CloseAndFlushAsync();
    return;
}

if (testEmail)
{
    try
    {
        var message = NotificationComposer.ComposeTest(notifications.SubjectPrefix, instanceName!, managementIp, DateTime.UtcNow, TimeZoneInfo.Local);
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

var repository = new SqlSnmpRepository(connectionString!);
builder.Services.AddSingleton<ISnmpRepository>(repository);
builder.Services.AddSingleton<INotificationRepository>(repository);
builder.Services.AddSingleton<ISnmpTransport>(sp =>
{
    var snmp = sp.GetRequiredService<IOptions<SnmpOptions>>().Value;
    return new SnmpV2cTransport(new IPEndPoint(IPAddress.Parse(snmp.TargetIp), snmp.Port), snmp.Community!, snmp.TimeoutMs);
});
builder.Services.AddSingleton<IOltCollector>(sp => new SnmpOltCollector(
    sp.GetRequiredService<ISnmpTransport>(),
    sp.GetRequiredService<IOptions<SnmpOptions>>().Value.ToWalkSettings(),
    mappings,
    sp.GetRequiredService<IOptions<PollingOptions>>().Value));
builder.Services.AddSingleton(sp => new PollingCoordinator(
    sp.GetRequiredService<IOltCollector>(),
    sp.GetRequiredService<ISnmpRepository>(),
    sp.GetRequiredService<IOptions<PollingOptions>>().Value,
    sp.GetRequiredService<IOptions<AlertOptions>>().Value,
    mappings,
    sp.GetRequiredService<IOptions<SnmpOptions>>().Value.TargetIp,
    sp.GetRequiredService<TimeProvider>(),
    sp.GetRequiredService<ILogger<PollingCoordinator>>()));

builder.Services.AddHostedService<PollingWorker>();
builder.Services.AddHostedService<RetentionWorker>();

if (notifications.Enabled)
{
    builder.Services.AddSingleton<IEmailSender>(new SmtpEmailSender(smtp));
    builder.Services.AddSingleton(sp => new NotificationDispatcher(
        sp.GetRequiredService<ISnmpRepository>(),
        sp.GetRequiredService<INotificationRepository>(),
        sp.GetRequiredService<IEmailSender>(),
        sp.GetRequiredService<IOptions<NotificationOptions>>().Value,
        instanceName!,
        managementIp,
        sp.GetRequiredService<TimeProvider>(),
        TimeZoneInfo.Local,
        sp.GetRequiredService<ILogger<NotificationDispatcher>>()));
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
