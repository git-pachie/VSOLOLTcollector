# Changelog

## 1.2.0 — One-command service install

### Added
- `install-service.cmd` / `install-service.ps1` and `uninstall-service.cmd` / `uninstall-service.ps1`, copied to the
  root of the publish folder. One command creates `appsettings.Production.json` (asks for missing values, secrets
  hidden), checks settings, database and OLT, creates the service (name, display name, description, startup type
  Automatic/AutomaticDelayed/Manual/Disabled, account Virtual/LocalService/NetworkService/LocalSystem/domain user/gMSA),
  sets restart on failure and permissions, and optionally starts it.
- `appsettings.Production.json` template in the publish folder (from `Deployment\`): every section, values to
  replace in `<angle brackets>`. The installer keeps filled-in values and asks only for remaining placeholders; the
  Worker refuses to start while a needed value is still a placeholder. `.gitignore` excludes any other
  `appsettings.Production.json`.
- `VSOL.SNMP.Worker.exe --validate`: checks configuration, connects to the database (and checks the schema is
  deployed) and reads sysName from the OLT, then exits (0 OK, 2 configuration, 3 database/OLT).

### Removed
- `Deployment\Install-CollectorService.ps1` and `Uninstall-CollectorService.ps1` (secrets in service environment
  variables); replaced by the installer above.

### Changed
- Missing-secret messages now mention `appsettings.Production.json`.

## 1.1.0 — E-mail notifications (M14)

### Added
- E-mail notifications through SMTP, off by default (`Notifications:Enabled`). One summary e-mail (text and HTML) per
  check with new and cleared ONU alerts and OLT unreachable/reachable changes, the ONU's PON/ONU, serial, name and latest
  Rx/Tx. Settings: `Notifications` (recipients, alert types, check interval, retry, max age) and `SmtpEmail`.
- Table `SnmpNotifications` (outbox) and procedures `usp_SnmpGetPendingNotifications`, `usp_SnmpUpdateNotifications`
  (granted to `SnmpCollector`). `usp_SnmpSaveOnuPoll` and `usp_SnmpSaveOltPoll` queue state changes; retention also
  removes old notifications.
- `VSOL.SNMP.Worker.exe --test-email` sends one test e-mail and exits (0 = sent, 1 = SMTP failed, 2 = configuration error).
- Tests: 120 (composer, options, dispatcher, SMTP round trip with a local server, outbox integration tests).

### Upgrade
- Run `Deploy-Database.ps1` before starting the new Worker (adds the table and procedures; no data changed).

## 1.0.2 — Production security and install scripts

### Added
- Database roles `SnmpCollector` and `SnmpWebReader` (`Database\Security\001_Roles.sql`), applied by the deployment
  script; verified with test users (collector cannot read tables; web reader cannot run collector or cleanup procedures).
- `Database\Deployment\Create-Logins.template.sql` for production logins (run manually by a server administrator).
- `Deployment\Install-CollectorService.ps1` and `Uninstall-CollectorService.ps1`: service registration, restart on
  failure, secrets as service-only environment variables (hidden prompts) with a restricted registry key.

### Changed
- `README.txt` now points to README.md and DEPLOYMENT_GUIDE.md.

## 1.0.1 — PON 2 ONU data

### Fixed
- ONUs on PON 2 had no serial, model or optical data. The V1600GT agent lists only one PON's ONUs in table walks but
  answers direct GETs for every PON. New `Polling:OnuTableAccess = Get` reads each ONU (listed by IF-MIB ifName) with
  one GET; undecodable values are skipped one OID at a time. Verified on hardware: 2/1–2/3 now match the web UI.
- Offline ONUs: serial taken from the auth table when the detail serial is empty (only if it is a GPON serial; never
  stored otherwise); optical `0.00` placeholders stored as NULL with raw kept; ONU name `N/A` stored as NULL.

### Changed
- ONU Status mapping validated against the web UI (Online/Offline on PON 2).
- Poll: 52 requests, about 44 s (was 61 requests, 56 s). Tests: 105.

## 1.0.0 — Collector service, database and OID mappings (M01–M16)

### Added
- **VSOL.SNMP.Core:** OID mapping model and validator, property storage rules, value conversion (text, integer,
  scaled, mW→dBm, status maps, MAC, GPON serial, duration text), serial normaliser, alert evaluator, options and polling
  coordinator (stale vs offline rules, derived PON ONU counts).
- **VSOL.SNMP.Infrastructure:** SNMP transport and walker (moved from Discovery), value reader, OLT collector (OLT GETs,
  table walks with index prefix, IF-MIB ifIndex resolution via ifName, merge on pon/onu), SQL Server repository
  (stored procedures, JSON batches, transient retry).
- **VSOL.SNMP.Worker:** hosted service with polling and retention workers, Windows Service support, Serilog console and
  daily file log per instance, startup configuration validation, 30 OID mappings from the hardware walk (29 enabled).
- **Database:** 13 tables, indexes, 4 views, serial-normalisation function, collector and web procedures,
  idempotent deployment script.
- **Tests:** 96 tests including 18 integration tests against SNMPDB.
- **Docs:** DATABASE_SCHEMA.md, DEPLOYMENT_GUIDE.md; OID_MAPPING.md rewritten from the hardware walk.

### Fixed
- Walker: responses the library cannot decode (an IpAddress value that is not 4 or 16 bytes on the V1600GT) stopped the
  walk. Batches are now halved and, if needed, the walker steps past the value and reports the skipped range.
- Walker: transport error detail reported the configured retries instead of the retries actually made.
- Transport: SharpSnmpLib exceptions are translated so messages cannot include the community.
- Worker: content root is the executable folder, so appsettings.json loads from any working directory.
- Worker: unreachable OLT is detected after the first unanswered scalar instead of timing out on every OID.
- Worker: configurations without an enabled OLT mapping, or with a malformed connection string, are rejected at startup.

### Findings
- Device uptime shown in the web UI is at 37950.1.1.5.10.12.5.8.0; sysUpTime (about 416 days) is the SNMP agent counter.

## M04.03 — Discovery menu, safe walk and CSV export

### Added
- Discovery console menu: test connection, system information, standard walk (system group or MIB-2), VSOL enterprise walk, full walk, CSV export, search.
- `SnmpWalker`: read-only GETBULK subtree walk. It enforces limits on results, duration, timeout, retries and repetitions. It stops at the subtree boundary, on endOfMibView and on non-increasing OIDs. On tooBig it halves the repetitions. Ctrl+C cancels the walk. Results gathered before any stop or failure are kept.
- CSV export with columns OID, DataType, RawValue, RawHex, WalkCategory, SourceIP and CollectedAtUtc. Files use RFC 4180 escaping and UTF-8 with BOM, and are named `Walk-<Category>-<timestamp>.csv` or `Export-All-<timestamp>.csv`.
- Each walk writes its CSV automatically, including partial results.
- OID search by subtree (whole-arc match) or by text in values and hex.
- System information adds sysContact, sysLocation, sysServices and hrSystemUptime, and prints raw TimeTicks.
- `appsettings.json` for SNMP limits. The community can come from user-secrets or the environment variable `VSOL_Snmp__Community`; otherwise the tool prompts for it.
- `VSOL.SNMP.Tests` (xUnit) project with 31 simulated tests for the walker, CSV and search.
- Documentation: README.md, OID_MAPPING.md, CHANGELOG.md.
- User-secrets entry `ConnectionStrings:SnmpDb` for the development database. Code does not read it yet.

### Changed
- `Program.cs`: the single-run connectivity check became menu option 1. Its output and `Connectivity-*.txt` report are unchanged.

## M04.02 — Connectivity test
- Four SNMP v2c GETs against the OLT with a text report. Verified against the device.
