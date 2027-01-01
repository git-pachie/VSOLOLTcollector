# VSOL SNMP Monitoring Service

A .NET 9 service that polls a VSOL GPON OLT over SNMP v2c (read-only) and stores OLT, PON port and ONU inventory,
status, optical readings and traffic in SQL Server. The existing web application reads the data through SQL views and
stored procedures. One service polls every OLT listed in `SNMPDevices` (V1600GT and V1600GS). No API, frontend,
MikroTik integration or SNMP writes.

Validated against a VSOL V1600GT (HW V3.2.2, FW V1.0.1R) at 192.168.111.201 with 2 PON ports and 17 ONUs.

## Solution layout

| Project | Purpose |
|---|---|
| VSOL.SNMP.Discovery | Console tool: connectivity test, system info, safe OID walks, CSV export, search |
| VSOL.SNMP.Worker | Collector service (console or Windows Service): polling, retention, logging |
| VSOL.SNMP.Core | Models, OID mapping, value conversion, alerts, polling rules (no SNMP or SQL dependencies) |
| VSOL.SNMP.Infrastructure | SNMP transport, safe GETBULK walker, OLT collector, SQL Server repository |
| VSOL.SNMP.Tests | 96 xUnit tests: simulated SNMP agent and integration tests against the development database |
| Database | Tables, Indexes, Views, StoredProcedures, Deployment script |

Documentation: `PROJECT_INSTRUCTIONS.md` (scope), `MODULE_TRACKER.md` (status), `OID_MAPPING.md` (verified OIDs),
`DATABASE_SCHEMA.md`, `DEPLOYMENT_GUIDE.md`, `CHANGELOG.md`.

## Requirements

- .NET 9 SDK (development) or runtime (servers); Visual Studio 2022 17.12+ optional
- nuget.org as a NuGet source (`dotnet nuget list source`)
- UDP 161 to the OLT, TCP to SQL Server 2016+

## Quick start (development)

```powershell
# 1. Secrets (once per machine; stored outside the repository). Full list: see "Secrets" below.
#    The OLTs (IP, name) are listed in VSOL.SNMP.Worker\appsettings.json under SNMPDevices.
dotnet user-secrets set "Snmp:Community" "<read-only community>" --project VSOL.SNMP.Worker
dotnet user-secrets set "SNMPDevices:1:CommunityName" "<OLT2 community>" --project VSOL.SNMP.Worker   # only if it differs
dotnet user-secrets set "ConnectionStrings:SnmpDb" "Server=<host>;Database=SNMPDB;User Id=<user>;Password=<password>;TrustServerCertificate=True" --project VSOL.SNMP.Worker

# 2. Database (safe to re-run)
powershell -NoProfile -ExecutionPolicy Bypass -File .\Database\Deployment\Deploy-Database.ps1

# 3. Build and test
dotnet build
dotnet test

# 4. Run the collector in a console (Ctrl+C to stop)
dotnet run --project VSOL.SNMP.Worker
```

Discovery, Worker and Tests share one user-secrets store (`UserSecretsId` 35941915-6f0b-49db-8a42-e58d291b4340).
`dotnet run --project VSOL.SNMP.Worker` uses the Development environment (launchSettings.json), which loads user-secrets.

## Production install

```powershell
# Dev PC: publish (self-contained; includes install-service.cmd)
dotnet publish .\VSOL.SNMP.Worker -c Release -r win-x64 --self-contained -o C:\temp\VSOL-publish

# Server: copy the folder to its final place, then in an elevated prompt
cd C:\WebApps\VSOL-SNMP-Collector
.\install-service.cmd -ServiceName VSOL-SNMP-Collector -Start
```

One service polls every OLT in `SNMPDevices` (`VSOL.SNMP.Worker\appsettings.json`). The publish folder includes `appsettings.Production.json` with every section in place and the values to replace in
`<angle brackets>` (SNMP community, SQL password, and the SMTP values if e-mail alerts are used). Edit it first, or
let the installer ask for the values that are still `<...>`; it keeps what you filled in. The installer then checks
the database and OLT and creates and starts the service. The collector refuses to start while a needed value is
still a placeholder. Options include
`-StartupType Automatic|AutomaticDelayed|Manual|Disabled`, `-Account Virtual|LocalService|NetworkService|LocalSystem|DOMAIN\user|DOMAIN\gmsa$`,
`-DisplayName` and `-Email`. Remove with `.\uninstall-service.cmd -ServiceName VSOL-SNMP-Collector`. Details:
`Deployment\VSOL-SNMP-Collector-Installation-Guide.pdf` (section 6) and `DEPLOYMENT_GUIDE.md`.

Database: run `Database\Deployment\VSOL-SNMP-Database.sql` in SSMS with the target database selected (complete,
idempotent schema), then `Create-Logins.template.sql` with real passwords.

### Run manually (without installing a service)

From the publish folder, after replacing the `<...>` values in `appsettings.Production.json`:

```powershell
.\VSOL.SNMP.Worker.exe --validate      # settings, database and every OLT; ends with "Checked 2 devices: 2 OK, 0 failed"
.\VSOL.SNMP.Worker.exe --test-email    # one test e-mail with the SmtpEmail settings
.\VSOL.SNMP.Worker.exe                 # collect from every OLT in this window; Ctrl+C to stop
```

For faster polls while testing, set `"PollingIntervalSeconds": 60` for the OLT in `appsettings.json` (back to 300
afterwards). A manual run stops when the window closes or you log off; install the service for 24/7 running. Do not
run it manually while the service is running. After the service is installed, use an Administrator PowerShell
(the settings file is then readable only by Administrators and the service).

## Discovery tool

```powershell
dotnet run --project VSOL.SNMP.Discovery
```

| Option | Action |
|---|---|
| 1 | Test SNMP connection (4 GETs, `Connectivity-*.txt`) |
| 2 | OLT system information |
| 3 | Standard walk: a) system group 1.3.6.1.2.1.1, b) MIB-2 1.3.6.1.2.1 |
| 4 | VSOL enterprise walk 1.3.6.1.4.1.37950 |
| 5 | Full walk 1.3.6.1 (asks for confirmation) |
| 6 | Export all session results to one CSV |
| 7 | Search by OID subtree or text |

Each walk saves `Walk-<Category>-<timestamp>.csv` in `Documents\VSOL-SNMP-Results\` (columns OID, DataType, RawValue,
RawHex, WalkCategory, SourceIP, CollectedAtUtc). Ctrl+C stops a walk and keeps results. Walk limits are in
`VSOL.SNMP.Discovery\appsettings.json`. Walk CSVs contain customer names and OLT configuration: keep them confidential.

## What the collector stores

For every OLT in `SNMPDevices`, every `PollingIntervalSeconds` (default 300), in parallel:

- OLT: model, name, firmware/hardware version, MAC, device uptime and agent uptime, reachability.
- PON ports (IF-MIB): name, admin/oper status, traffic counters and bit rate, registered/online/offline ONU counts.
- ONUs: serial, vendor, model, versions, description, status, last disconnect reason, Rx/Tx power (dBm),
  temperature, voltage, bias current, traffic counters and bit rate.
- Alerts: ONU offline (as reported by the OLT), Rx power below -27 dBm or above -8 dBm (configurable).
- E-mail notifications (off by default): one summary e-mail when alerts are raised or cleared and when the OLT becomes
  unreachable or reachable again. Settings in `Notifications` and `SmtpEmail`; check them with
  `VSOL.SNMP.Worker.exe --test-email`.
- History for 90 days (configurable), cleaned in batches; current and inventory rows are never deleted.

If the OLT is unreachable or a table cannot be read, last readings are kept and flagged stale; ONUs are never marked
offline for that reason. Each poll is logged in `SnmpPollingLogs` and in `logs\vsol-snmp-collector-<date>.log`
(each line names its OLT).

## Secrets

Never stored in source files, logs or CSV exports.

| Key | Used by | Development | Production |
|---|---|---|---|
| `Snmp:Community` (shared by all OLTs) | Discovery, Worker | user-secrets | `appsettings.Production.json` |
| `SNMPDevices:<n>:CommunityName` (one OLT, optional) | Worker | user-secrets | `appsettings.Production.json`, same array position |
| `Snmp:TargetIp` | Discovery only (the Worker uses `SNMPDevices`) | user-secrets | — |
| `ConnectionStrings:SnmpDb` | Worker, Tests, Deploy script | user-secrets | `appsettings.Production.json` |
| `SmtpEmail:Host`, `Username`, `Password`, `FromEmail` | Worker (e-mail alerts) | user-secrets | `appsettings.Production.json` |

In production, environment variables with the `VSOL_` prefix also work and override the files, for example
`VSOL_Snmp__Community` or `VSOL_SmtpEmail__Password` (`__` replaces `:`).

### Development: user-secrets

Run from the solution folder. Discovery, Worker and Tests share one store (`UserSecretsId`
35941915-6f0b-49db-8a42-e58d291b4340), so each value is set once.

```powershell
# OLTs and database (OLT IPs and names come from SNMPDevices in appsettings.json)
dotnet user-secrets set "Snmp:Community" "<read-only community>" --project VSOL.SNMP.Worker
dotnet user-secrets set "SNMPDevices:1:CommunityName" "<OLT2 community>" --project VSOL.SNMP.Worker   # only if OLT2's differs
dotnet user-secrets set "Snmp:TargetIp" "192.168.111.201" --project VSOL.SNMP.Worker                 # Discovery tool only
dotnet user-secrets set "ConnectionStrings:SnmpDb" "Server=192.168.7.52;Database=SNMPDB;User Id=<user>;Password=<password>;TrustServerCertificate=True" --project VSOL.SNMP.Worker

# E-mail alerts (SMTP login)
dotnet user-secrets set "SmtpEmail:Host" "<smtp server>" --project VSOL.SNMP.Worker
dotnet user-secrets set "SmtpEmail:Username" "<smtp login>" --project VSOL.SNMP.Worker
dotnet user-secrets set "SmtpEmail:Password" "<smtp password>" --project VSOL.SNMP.Worker
dotnet user-secrets set "SmtpEmail:FromEmail" "<sender address>" --project VSOL.SNMP.Worker

# Optional: turn e-mail on and set recipients on this PC only (list items are :0, :1, ...)
dotnet user-secrets set "Notifications:Enabled" "true" --project VSOL.SNMP.Worker
dotnet user-secrets set "Notifications:Recipients:0" "you@yourdomain.com" --project VSOL.SNMP.Worker
dotnet user-secrets set "Notifications:Recipients:1" "noc@yourdomain.com" --project VSOL.SNMP.Worker

# Check, then send a test e-mail
dotnet user-secrets list --project VSOL.SNMP.Worker
dotnet run --project VSOL.SNMP.Worker -- --test-email
```

- Key names must match exactly, with `:` between levels (`SmtpEmail:Password`, not `SmtpEmail.Password`).
- `SmtpEmail:Port` (587), `EnableSsl` (true), `FromName` (SanShare) and `TimeoutSeconds` (30) come from
  `appsettings.json`; set them in user-secrets only if your server needs other values. Port 465 is not supported.
- User-secrets are stored in `%APPDATA%\Microsoft\UserSecrets\35941915-6f0b-49db-8a42-e58d291b4340\secrets.json`.
  They work only for your Windows account on this PC, and the Worker reads them only in the Development environment
  (`dotnet run`, or `$env:DOTNET_ENVIRONMENT = "Development"` before running the exe).
- `dotnet user-secrets set` leaves the value in PowerShell history. Afterwards run `Clear-History` and delete the file
  shown by `(Get-PSReadLineOption).HistorySavePath`.
- To remove a value: `dotnet user-secrets remove "<key>" --project VSOL.SNMP.Worker`.

Use a dedicated least-privilege SQL login (`svc_vsol_snmp_collector`, see `Database\Deployment\Create-Logins.template.sql`)
in production, not the development login.

## Status

See `MODULE_TRACKER.md`.
