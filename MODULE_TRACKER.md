# Module tracker
Allowed statuses: Done, Partial, Pending, Not Done. Done requires appropriate validation. "Hardware" means the real
V1600GT at 192.168.111.201 and the development database SNMPDB; "simulated" means unit tests with a fake SNMP agent.

| ID | Module | Priority | Status | Validation |
|---|---|---|---|---|
| M01 | Requirements | Essential | Done | Scope in PROJECT_INSTRUCTIONS.md; architecture implemented as specified (Discovery, Worker, Core, Infrastructure, Tests, Database folders, documentation set) |
| M02 | .NET Worker Service | Essential | Done | Hardware: Worker polled the OLT for several consecutive cycles into SNMPDB, all Success. Windows Service hosting enabled (AddWindowsService); service installation itself not performed (see M16) |
| M03 | Configuration | Essential | Done | appsettings per instance (SNMP, polling, retention, alerts, OID mappings, logging); secrets from user-secrets/environment only; startup validation tested (exit code 2, problems listed, no secret values) |
| M04 | SNMP Connectivity and Discovery | Essential | Done | Hardware: 4/4 GETs, enterprise walk complete (11,792 OIDs, 2 undecodable values skipped), MIB-2 walk complete (1,725 OIDs), CSV export; 34 walker/CSV/search tests |
| M05 | ONU Inventory | Essential | Done | Hardware: 17 ONUs stored with normalised serial, vendor, model, versions, description; serial-first identity and slot fallback tested against SNMPDB. HardwareVersion and Name are Candidate mappings |
| M06 | Optical Power Monitoring | Essential | Done | ONU Rx/Tx power verified against the web UI ONU Optical Information page (14 ONUs on PON 1: Rx within 0.17 dBm, Tx within 0.27 dBm); offline ONUs stored as NULL. Temperature, voltage and bias come from the same OLT table but are not shown on that page (unconfirmed). OLT Rx per ONU and PON Tx power are not exposed over SNMP by this firmware |
| M07 | SQL Server Database | Essential | Done | Deployed to SNMPDB (13 tables, 12 indexes, 4 views, 1 function, 12 procedures); deployment re-run without changes; 18 integration tests |
| M08 | Database Repository | Essential | Done | Stored-procedure repository with JSON batches, parameterised, SqlClient transient retry; idempotent retries verified (no duplicate history) |
| M09 | Polling Service | Essential | Done | Hardware: immediate first poll then fixed interval, no overlapping cycles, ~61 requests and ~55 s per poll; stale vs offline rules tested |
| M10 | Logging and Error Handling | Essential | Done | Daily log file per instance plus console; tested: invalid config, unreachable OLT (detected in 2.8 s, rows stale), database unreachable (cycle fails, service continues), malformed connection string rejected at startup |
| M11 | Data Retention | Essential | Done | Batched cleanup of history, logs and cleared alerts; configurable days; inventory/current never deleted (integration test); runs in Worker (hardware run logged) |
| M12 | Customer Mapping | Integration | Done | Owner decision: customer linking is handled in another application. Optional objects remain available and tested (SnmpCustomerMapping, usp_SnmpSetCustomerMapping, CustomerRef in vw_SnmpOnuStatus); ONUs are identified by normalised SerialNumber for joining |
| M13 | Existing Web Integration | Integration | Done | Views (OLT, PON, ONU, active alerts) and read procedures tested against SNMPDB. Wiring the web application to them is done in the web application |
| M14 | Notifications | Optional | Done | E-mail via SMTP (`SmtpEmail`, `Notifications`; off by default). Database outbox SnmpNotifications queues alert raise/clear and OLT unreachable/reachable changes (retry-safe, integration tested); NotificationWorker sends one summary e-mail per check, retries SMTP failures, expires old events, filters alert types; `--test-email` checks SMTP. SMTP send tested against a local SMTP server; sending through the owner's real SMTP server still to be checked with `--test-email` |
| M15 | Testing and Validation | Essential | Done | 105 automated tests pass (unit, simulated agent, SNMPDB integration) plus hardware end-to-end runs. Verified against the web UI: ONU Rx/Tx power (14 ONUs), ONU status, model and serial (PON 2), OLT versions, uptime. Remaining Candidate mappings are listed below |
| M16 | Deployment and Documentation | Essential | Done | README, DEPLOYMENT_GUIDE, DATABASE_SCHEMA, OID_MAPPING, CHANGELOG; Release publish verified; least-privilege roles deployed and verified (10 allow/deny checks); login template; service install/uninstall scripts (syntax-checked). Owner decision: service installation and production logins are done manually by the owner (DEPLOYMENT_GUIDE.md) |

## Outstanding items

1. Owner: install the Windows Service and create production logins (DEPLOYMENT_GUIDE.md, Create-Logins.template.sql).
2. Optional: confirm ONU temperature, hardware version and name against the web UI ONU detail page (Candidate/Walk mappings).
3. Optional: decide `Alerts:LowRxPowerDbm` (-27 now; the OLT web UI treats -28 to -8 dBm as Good) or set `Alerts:Enabled` to false.
4. Unconfirmed OIDs left disabled or unmapped: ONU distance (37950.1.1.6.1.1.4.1.9), OLT value 37950.1.1.5.10.12.5.9.0 (59).
