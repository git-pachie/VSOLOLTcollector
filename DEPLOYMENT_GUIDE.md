# Deployment guide — VSOL SNMP Collector

One collector instance polls one OLT. For more OLTs, install more instances, each with its own folder, settings and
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
dotnet publish .\VSOL.SNMP.Worker -c Release -o C:\Services\VSOL-SNMP\olt-192-168-111-201
```

Add `-r win-x64 --self-contained` if the .NET runtime is not installed on the server.

## 4. Per-instance settings

Edit `appsettings.json` in the publish folder, or add `appsettings.Production.json` next to it:

| Setting | Meaning |
|---|---|
| Polling:InstanceName | Unique name for this OLT, for example `vsol-v1600gt-192-168-111-201`. Also the log file name |
| Polling:IntervalSeconds | Poll interval, default 300 |
| Snmp:TargetIp | OLT management IP |
| Snmp:TimeoutMs, Retries, MaxRepetitions, MaxDurationSeconds | SNMP limits per request and per walk |
| Retention:HistoryDays, BatchSize, RunIntervalHours | History cleanup |
| Alerts:LowRxPowerDbm, HighRxPowerDbm | Rx power alert thresholds |
| Notifications:Enabled, Recipients, AlertTypes | E-mail alerts (off by default); recipients; which alert types to e-mail (empty = all) |
| Notifications:CheckIntervalSeconds, RetryMinutes, MaxAgeHours | Outbox check interval, wait after an SMTP failure, maximum event age to send |
| SmtpEmail:Host, Port, EnableSsl, FromEmail, FromName, TimeoutSeconds | SMTP server (port 587 with STARTTLS; 465 is not supported) |
| SmtpEmail:Username, Password | SMTP login: a secret, keep it out of git (environment variables `VSOL_SmtpEmail__Username`, `VSOL_SmtpEmail__Password`, or a server-only appsettings.Production.json) |

Check SMTP settings with `VSOL.SNMP.Worker.exe --test-email` (sends one e-mail to the recipients and exits; 0 = sent).
| OidMappings | OIDs collected; see OID_MAPPING.md. Only `Enabled: true` entries are polled |
| Logging:Folder | Log folder; empty means `logs` next to the executable |

Secrets are never put in appsettings files. Provide them as environment variables of the service (step 5):

| Variable | Value |
|---|---|
| `VSOL_Snmp__Community` | Read-only SNMP community |
| `VSOL_ConnectionStrings__SnmpDb` | SQL Server connection string for the collector login |

Run the executable once from a console to check configuration; it exits with code 2 and lists every problem if
something is missing or invalid (values of secrets are never printed).

## 5. Windows Service

Run in an elevated PowerShell:

```powershell
.\Deployment\Install-CollectorService.ps1 -InstanceName olt-192-168-111-201 `
    -ExePath C:\Services\VSOL-SNMP\olt-192-168-111-201\VSOL.SNMP.Worker.exe -Start
```

The script prompts (hidden input) for the SNMP community and the collector's connection string, registers the
service `VSOL-SNMP-<instance>` under the virtual account `NT SERVICE\VSOL-SNMP-<instance>` (or `-ServiceAccount` /
`-ServiceCredential`), sets restart-on-failure, stores the secrets as service-only environment variables, limits the
service registry key to SYSTEM, Administrators and the service account, and grants the account write access to `logs`.
With a virtual account and SQL authentication, use the collector SQL login in the connection string.
To remove: `.\Deployment\Uninstall-CollectorService.ps1 -InstanceName olt-192-168-111-201`.

Manual equivalent:

```powershell
$name = 'VSOL-SNMP-olt-192-168-111-201'
$path = 'C:\Services\VSOL-SNMP\olt-192-168-111-201\VSOL.SNMP.Worker.exe'
New-Service -Name $name -BinaryPathName "`"$path`"" -DisplayName "VSOL SNMP Collector (olt-192-168-111-201)" -StartupType Automatic

# Service-only environment variables (REG_MULTI_SZ), readable by the service, not by other users' processes.
$key = "HKLM:\SYSTEM\CurrentControlSet\Services\$name"
New-ItemProperty -Path $key -Name Environment -PropertyType MultiString -Force -Value @(
    'VSOL_Snmp__Community=<community>',
    'VSOL_ConnectionStrings__SnmpDb=<connection string>')

# Restart automatically after failures (60 s delay; reset counter after one day).
sc.exe failure $name reset= 86400 actions= restart/60000/restart/60000/restart/60000

Start-Service $name
```

Restrict read access to the registry key and the publish folder to administrators and the service account.

## 6. Verify

- Log file: `<publish folder>\logs\<InstanceName>-<date>.log` (daily files, 30 kept). Look for
  `Poll of <instance> finished: Success`.
- Database:

```sql
SELECT TOP (10) * FROM dbo.SnmpPollingLogs ORDER BY StartedAtUtc DESC;
SELECT * FROM dbo.vw_SnmpOltStatus;
SELECT * FROM dbo.vw_SnmpOnuStatus ORDER BY PonIndex, OnuIndex;
```

Measured on the V1600GT (2 PON, 17 ONUs): about 61 SNMP requests and 55 seconds per poll. The OLT answers ONU tables
slowly (about 1 s per request), so keep the interval at 300 s or more.

## 7. Behaviour on failures

| Failure | Behaviour |
|---|---|
| OLT unreachable | Logged as `Unreachable`; detected after the first scalar request (and its retries) gets no answer. PON/ONU rows keep last readings with IsStale = 1. No ONU is marked offline |
| One table walk incomplete | That scope (PON or ONU) is marked stale; the poll is logged as `Partial` |
| Undecodable SNMP value | The walker steps past it and logs the skipped range; the rest of the column is kept |
| Database unavailable | SqlClient retries transient errors (4 tries, exponential). If it still fails, the cycle is logged as failed in the log file and the next cycle runs on schedule |
| Service crash | Windows restarts it (step 5) |

## 8. Upgrade

Stop the service, redeploy the database scripts, publish over the folder (keep your `appsettings.Production.json`), start the service.

## 9. More OLTs

Repeat steps 3–5 with a new folder, `Polling:InstanceName`, `Snmp:TargetIp`, service name and environment values.
OID mappings are firmware-specific: run the Discovery tool against each new OLT model or firmware before enabling mappings.
