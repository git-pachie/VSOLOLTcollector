# Deployment guide — VSOL SNMP Collector

One collector service polls every OLT listed in `SNMPDevices` in `appsettings.json` (see section 9). Older
configurations with a single `Snmp`/`Polling` OLT still work. Previously each OLT needed its own folder, settings and
service name.

## 1. Prerequisites

- Windows Server or Windows 10/11 with the .NET 9 Runtime (or publish self-contained, see below).
- UDP 161 from the collector host to the OLT management IP.
- TCP to SQL Server. Dedicated logins: one for the collector (role `SnmpCollector`) and one for the web application
  (role `SnmpWebReader`). Do not use the development login `ai_user` or a db_owner login in production.
- A dedicated read-only SNMP v2c community on the OLT.

## 2. Database

From the solution folder, on a machine that can reach SQL Server:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\Database\Deployment\Deploy-Database.ps1 -ConnectionString "<connection string>"
```

Alternative without PowerShell: run `Database\Deployment\VSOL-SNMP-Database.sql` (the complete schema in one file) in
SSMS with the target database selected, or `sqlcmd -S <server> -d SNMPDB -E -b -i VSOL-SNMP-Database.sql`. It is
idempotent and refuses to run in a system database. Rebuild it with `Database\Deployment\Build-FullScript.ps1` after
changing any file under `Database\`.

`-ExecutionPolicy Bypass` applies to that one process only. Without `-ConnectionString` the script uses the development
connection string from user-secrets. The script can be re-run after upgrades; it never drops tables or deletes data.

The deployment also creates two database roles (`Database\Security\001_Roles.sql`):

| Role | Can | Cannot |
|---|---|---|
| SnmpCollector | EXECUTE the 8 collector procedures | read or change tables or views directly |
| SnmpWebReader | SELECT the 4 views; EXECUTE the read procedures and usp_SnmpSetCustomerMapping | read tables directly; run collector or cleanup procedures |

Verified on SNMPDB with test users in each role (10 allow/deny checks). Then, as a server administrator, edit and run
`Database\Deployment\Create-Logins.template.sql` to create the logins and add them to the roles.

## 3. Publish

```powershell
dotnet publish .\VSOL.SNMP.Worker -c Release -r win-x64 --self-contained -o C:\temp\VSOL-publish-new
```

Copy the folder to its final place on the server, for example `C:\WebApps\VSOL-SNMP-Collector`.

## 4. Settings

`appsettings.json` (in git, no secrets) holds the OLT list and normal settings; `appsettings.Production.json`
(server only) holds the secrets and overrides values of the same name:

| Setting | Meaning |
|---|---|
| SNMPDevices | The OLTs to poll: Identifier, TargetIp, InstanceName, PollingIntervalSeconds and SNMP limits per OLT (section 9) |
| Snmp:Community | Shared SNMP community (appsettings.Production.json); per-OLT `SNMPDevices:<n>:CommunityName` overrides it |
| Retention:HistoryDays, BatchSize, RunIntervalHours | History cleanup |
| Alerts:LowRxPowerDbm, HighRxPowerDbm | Rx power alert thresholds |
| Notifications:Enabled, Recipients, AlertTypes | E-mail alerts (off by default); recipients; which alert types to e-mail (empty = all) |
| Notifications:CheckIntervalSeconds, RetryMinutes, MaxAgeHours | Outbox check interval, wait after an SMTP failure, maximum event age to send |
| SmtpEmail:Host, Port, EnableSsl, FromEmail, FromName, TimeoutSeconds | SMTP server (port 587 with STARTTLS; 465 is not supported). Gmail: `smtp.gmail.com`, 587, App Password |
| SmtpEmail:Username, Password | SMTP login: a secret, keep it out of git (environment variables `VSOL_SmtpEmail__Username`, `VSOL_SmtpEmail__Password`, or a server-only appsettings.Production.json) |

Check SMTP settings with `VSOL.SNMP.Worker.exe --test-email` (sends one e-mail to the recipients and exits; 0 = sent).
| OidMappings | OIDs collected; see OID_MAPPING.md. Only `Enabled: true` entries are polled |
| Logging:Folder, FileName | Log folder (empty = `logs` next to the executable) and file name (`vsol-snmp-collector`) |

Secrets (SNMP community, connection string, SMTP login) go in `appsettings.Production.json` next to the executable,
which exists only on the server and is never committed. The installer (step 5) writes it. Environment variables with
the `VSOL_` prefix (for example `VSOL_Snmp__Community`) also work and override the files.

Check configuration, database and OLT without polling: `VSOL.SNMP.Worker.exe --validate` (exit 0 = OK, 2 = setting
missing or invalid, 3 = database or OLT check failed; secret values are never printed).

## 5. Windows Service

The publish folder contains `install-service.cmd` and `uninstall-service.cmd`. Copy the folder to its final place,
then in an elevated prompt:

```powershell
cd C:\WebApps\VSOL-SNMP-Collector
.\install-service.cmd -ServiceName VSOL-SNMP-Collector -Start
```

One service polls every OLT in `SNMPDevices`. The installer:

1. Completes `appsettings.Production.json`. The publish folder ships it with all sections and `<...>` placeholders
   (source: `Deployment\appsettings.Production.json`). Values already filled in are kept, parameters override, and
   only remaining placeholders are asked for (community and passwords hidden). `-Reconfigure` asks for everything.
2. Runs `VSOL.SNMP.Worker.exe --validate` and stops if a check fails (unless `-SkipValidation`); sends a test e-mail
   when e-mail alerts are on.
3. Creates the service (startup type, account, description), restart on failure after 60 s.
4. Grants the account read on the folder and modify on `logs`; `appsettings.Production.json` is limited to
   Administrators, SYSTEM and the service account. Domain users and gMSAs get "Log on as a service".
5. Starts the service with `-Start`.

| Parameter | Default | Meaning |
|---|---|---|
| `-ServiceName` | VSOL-SNMP-Collector | Service name; one service for all OLTs |
| `-DisplayName`, `-Description` | standard text | Shown in services.msc |
| `-StartupType` | Automatic | Automatic, AutomaticDelayed, Manual, Disabled |
| `-Account` | Virtual | Virtual (`NT SERVICE\<name>`), LocalService, NetworkService, LocalSystem, `DOMAIN\user` (password asked, or `-Credential`), `DOMAIN\gmsa$` |
| `-Start` | off | Start after installing |
| `-InstanceName`, `-OltIp` | from appsettings.json | Only for an old single-OLT configuration; ignored with `SNMPDevices` |
| `-SqlServer`, `-Database` (SNMPDB), `-SqlUser` | asked | Connection string; SQL password always asked |
| `-WindowsAuth` | off | Integrated Security as the service account |
| `-NoTrustServerCertificate` | off | Require a trusted SQL certificate |
| `-Email` | off | Set up e-mail alerts (SMTP and recipients asked) |
| `-Reconfigure` | off | Rewrite appsettings.Production.json (old one kept as .bak) |
| `-SkipValidation` | off | Install even if the database/OLT check fails |

Full help: `Get-Help .\install-service.ps1 -Detailed`. Remove: `.\uninstall-service.cmd -ServiceName VSOL-SNMP-Collector`
(removes only the service; folder, settings, logs and database data stay, so running the installer again reinstalls
with the same settings).

## 6. Verify

- Log file: `<install folder>\logs\vsol-snmp-collector-<date>.log` (daily files, 30 kept; with a single OLT it is
  named after that OLT's InstanceName). Look for one `Poll of <instance> finished: Success` line per OLT.
- Database:

```sql
SELECT TOP (10) d.InstanceName, l.StartedAtUtc, l.Outcome, l.PonCount, l.OnuCount
FROM dbo.SnmpPollingLogs l JOIN dbo.SnmpOltDevices d ON d.OltId = l.OltId ORDER BY l.StartedAtUtc DESC;
SELECT * FROM dbo.vw_SnmpOltStatus;
SELECT * FROM dbo.vw_SnmpOnuStatus ORDER BY OltInstanceName, PonIndex, OnuIndex;
```

Measured with both OLTs polled by one service: V1600GT (2 PON, 17 ONUs) 53 requests, about 41 s; V1600GS (1 PON,
53 ONUs) 116 requests, about 25 s. The OLTs answer ONU tables slowly, so keep each interval at 300 s or more.

### Run manually (without a service)

From the install or publish folder (Administrator PowerShell once the service is installed):

| Command | Does |
|---|---|
| `.\VSOL.SNMP.Worker.exe --validate` | Checks settings, database and every OLT (`Checked N devices: N OK, 0 failed`); exit 0 OK, 2 setting, 3 database/OLT |
| `.\VSOL.SNMP.Worker.exe --test-email` | Sends one test e-mail |
| `.\VSOL.SNMP.Worker.exe` | Collects in the console until Ctrl+C |
| `"PollingIntervalSeconds": 60` for the OLT in appsettings.json | Polls that OLT every minute (testing; set back to 300) |

Stop the service first if it is installed (`Stop-Service VSOL-SNMP-Collector`), so the OLTs are not polled twice.

### Common installer and e-mail errors

| Error | Fix |
|---|---|
| `Setting the account failed ... 1057` | Installer from before the virtual-account fix; use the current `install-service.ps1` and run it again |
| `marked for deletion` (1072) | Close services.msc / Event Viewer and run again |
| `No such host is known` on `--test-email` | `SmtpEmail:Host` misspelled (for example `stmp.gmail.com`) |
| `5.7.0 Authentication Required` | Gmail needs an App Password (2-Step Verification on), full address as `Username` and `FromEmail` |

## 7. Behaviour on failures

| Failure | Behaviour |
|---|---|
| OLT unreachable | Logged as `Unreachable`; detected after the first scalar request (and its retries) gets no answer. PON/ONU rows keep last readings with IsStale = 1. No ONU is marked offline |
| One table walk incomplete | That scope (PON or ONU) is marked stale; the poll is logged as `Partial` |
| Undecodable SNMP value | The walker steps past it and logs the skipped range; the rest of the column is kept |
| Database unavailable | SqlClient retries transient errors (4 tries, exponential). If it still fails, the cycle is logged as failed in the log file and the next cycle runs on schedule |
| Service crash | Windows restarts it (step 5) |

## 8. Upgrade

Copy the new files over the folder without touching the settings file, for example
`robocopy <new publish folder> <install folder> /E /XF appsettings.Production.json` (not `/MIR`). Every publish
folder contains the placeholder `appsettings.Production.json`; copying it over an install replaces the real settings.

Order: stop the service, run `VSOL-SNMP-Database.sql` (or `Deploy-Database.ps1`) if the database changed, copy the
files as above, start the service. The copy replaces `appsettings.json`, including `SNMPDevices`: keep the OLT list in
the repo, or also exclude `appsettings.json`.

### From one service per OLT (1.2) to one service for all OLTs (1.3)

1. `uninstall-service.cmd -ServiceName <old name>` for each old service (files and data stay); stop console runs.
2. Copy the new build to one folder, for example `C:\WebApps\VSOL-SNMP-Collector`, and copy one old
   `appsettings.Production.json` into it (its old `Polling`/`Snmp:TargetIp` values are ignored; `Snmp:Community`, the
   connection string and SMTP are used).
3. `VSOL.SNMP.Worker.exe --validate` must report `Checked N devices: N OK`. An OLT that `did not answer SNMP` needs its
   own `CommunityName` at its `SNMPDevices` position in appsettings.Production.json.
4. `install-service.cmd -ServiceName VSOL-SNMP-Collector -Start`.

An OLT keeps its history when its `InstanceName` is unchanged.

## 9. More OLTs (SNMPDevices)

Add an entry to `SNMPDevices` in `appsettings.json` and restart the service. Each entry:

| Field | Default | Meaning |
|---|---|---|
| `Identifier` (or `Identifer`) | required | Short unique name used in logs and checks |
| `TargetIp`, `Port` | -, 161 | OLT address |
| `InstanceName` | required | Unique OLT name in the database (changing it creates a new OLT record) |
| `CommunityName` | `Snmp:Community` | Secret: only in appsettings.Production.json or user-secrets, at the same array position |
| `PollingIntervalSeconds` | 300 | Poll interval for this OLT |
| `TimeoutMs`, `Retries`, `MaxRepetitions`, `MaxResults`, `MaxDurationSeconds` | 5000, 2, 10, 20000, 120 | SNMP limits |
| `PollingOnuIndexMode`, `PollingOnuTableAccess`, `PollingTableIndexPrefix`, `PollingIfNamePattern` | PonOnu, Get, auto, both models | Keep the defaults for V1600GT/V1600GS |
| `Enabled` | true | `false` skips the OLT |

Per-OLT community in appsettings.Production.json (empty braces for OLTs that use the shared `Snmp:Community`):
`"SNMPDevices": [ { }, { "CommunityName": "<OLT2 community>" } ]`. In development:
`dotnet user-secrets set "SNMPDevices:1:CommunityName" "<OLT2 community>" --project VSOL.SNMP.Worker`.

`--validate` checks every OLT (`Checked N devices: N OK, 0 failed`). The log file is
`logs\vsol-snmp-collector-<date>.log` (`Logging:FileName`); each line names the OLT.
OID mappings are firmware-specific: run the Discovery tool against each new OLT model or firmware before enabling mappings.
