# VSOL SNMP Monitoring Service

A .NET 9 service that polls a VSOL GPON OLT over SNMP v2c (read-only) and stores OLT, PON port and ONU inventory,
status, optical readings and traffic in SQL Server. The existing web application reads the data through SQL views and
stored procedures. One OLT per instance. No API, frontend, MikroTik integration or SNMP writes.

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
# 1. Secrets (once per machine; stored outside the repository)
cd VSOL.SNMP.Discovery
dotnet user-secrets set "Snmp:Community" "<read-only community>"
dotnet user-secrets set "ConnectionStrings:SnmpDb" "Server=<host>;Database=SNMPDB;User Id=<user>;Password=<password>;TrustServerCertificate=True;Encrypt=True"
cd ..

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
For production, see `DEPLOYMENT_GUIDE.md`.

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

Every `Polling:IntervalSeconds` (default 300):

- OLT: model, name, firmware/hardware version, MAC, device uptime and agent uptime, reachability.
- PON ports (IF-MIB): name, admin/oper status, traffic counters and bit rate, registered/online/offline ONU counts.
- ONUs: serial, vendor, model, versions, description, status, last disconnect reason, Rx/Tx power (dBm),
  temperature, voltage, bias current, traffic counters and bit rate.
- Alerts: ONU offline (as reported by the OLT), Rx power below -27 dBm or above -8 dBm (configurable).
- History for 90 days (configurable), cleaned in batches; current and inventory rows are never deleted.

If the OLT is unreachable or a table cannot be read, last readings are kept and flagged stale; ONUs are never marked
offline for that reason. Each poll is logged in `SnmpPollingLogs` and in `logs\<instance>-<date>.log`.

## Secrets

Never stored in source files, logs or CSV exports.

| Key | Used by | Development | Production |
|---|---|---|---|
| `Snmp:Community` | Discovery, Worker | user-secrets | service environment variable `VSOL_Snmp__Community` |
| `ConnectionStrings:SnmpDb` | Worker, Tests, Deploy script | user-secrets | service environment variable `VSOL_ConnectionStrings__SnmpDb` |

Use a dedicated least-privilege SQL login and a trusted certificate in production (`TrustServerCertificate=True` is for development).

## Status

See `MODULE_TRACKER.md`.
