# VSOL SNMP Monitoring Service — Master Project Instructions

## Objective and scope
Develop a standalone C# .NET 9 SNMP monitoring service for SanShare and Netora VSOL GPON OLTs. Collect device and ONU inventory, status, optical power and other verified properties into Microsoft SQL Server. The existing web application reads SQL views or stored procedures directly. No new API, web app, frontend, MikroTik integration, multi-OLT orchestration or SNMP writes.

One OLT per instance; deploy separate instances for additional OLTs. Production application: .NET Worker Service, Windows Service capable. Default polling: five minutes; history retention: 90 days. Both configurable. Use Lextm.SharpSnmpLib and SNMP v2c read-only. Never hardcode, log or commit credentials.

## Confirmed device and progress
| Property | Value |
|---|---|
| Model | VSOL V1600GT |
| Hardware | V3.2.2 |
| Firmware | V1.0.1R |
| Software created | 21 April 2025 |
| System name | gpon-olt_2GPON |
| Management IP | 192.168.111.201 |
| Ports | 2 GPON, 4 GE |
| SNMP | v2c, UDP 161, dedicated read-only community configured |
| Enterprise root | 1.3.6.1.4.1.37950 |
| System Object ID | 1.3.6.1.4.1.37950.1.1.5.10.14.1 |

Existing VSOL.SNMP.Discovery Visual Studio console project is loaded in Kiro. Network ping succeeded (0% loss, 1–2 ms), NuGet restore and .NET 9 build succeeded, and all four SNMP GET variables returned responses:

| OID | Property | Value |
|---|---|---|
| 1.3.6.1.2.1.1.1.0 | sysDescr | V1600GT |
| 1.3.6.1.2.1.1.2.0 | sysObjectID | 1.3.6.1.4.1.37950.1.1.5.10.14.1 |
| 1.3.6.1.2.1.1.3.0 | sysUpTime | 415.18:30:29.1700000 |
| 1.3.6.1.2.1.1.5.0 | sysName | gpon-olt_2GPON |

Uptime differs from the web UI (10 days); investigate before treating it as validated. Preserve working code; do not recreate unnecessarily.

## Architecture
VSOL OLT → SNMP v2c → .NET 9 Worker → SQL Server → existing web application. Collector operates independently of web application.

Proposed solution projects: VSOL.SNMP.Discovery (diagnostics), VSOL.SNMP.Worker (production), VSOL.SNMP.Core (models/interfaces/business logic), VSOL.SNMP.Infrastructure (SNMP and SQL implementations), VSOL.SNMP.Tests. Reuse communication components. Database folders: Tables, Indexes, Views, StoredProcedures, Deployment. Documentation: PROJECT_INSTRUCTIONS.md, MODULE_TRACKER.md, OID_MAPPING.md, DATABASE_SCHEMA.md, CHANGELOG.md, DEPLOYMENT_GUIDE.md. Do not reorganise existing working project unnecessarily.

## Target properties (not yet confirmed supported)
- OLT: name, model, serial, MAC, hardware/firmware, CPU, memory, temperature, uptime, power supply status.
- PON: port ID, administrative/operational status, registered/online/offline ONU counts, PON Tx optical power, traffic counters.
- ONU: ID, PON port, serial, name/description, manufacturer, model, MAC, hardware/firmware, registration and online/offline status, last disconnect reason.
- Optical/health: ONU Rx, ONU Tx, OLT Rx per ONU, distance, temperature, voltage, laser bias current.
- Network: upload/download counters and calculated bandwidth, Ethernet port status if supported.

Only implement verified OIDs. ONU Rx is downstream received from OLT (1490 nm); ONU Tx is upstream transmitted to OLT (1310 nm); OLT Rx is received from individual ONU; OLT PON Tx is transmitted from PON port. Store validated power in dBm and retain raw values. Verify scaling, signed representation and invalid sentinels against MIB or actual UI readings. Unavailable is NULL or explicit status, never zero. Do not invent OIDs or assume other firmware compatibility.

## Proposed SQL Server design (finalise after discovery)
SnmpOltDevices, SnmpOltCurrentStatus, SnmpOltHistory, SnmpPonPorts, SnmpPonCurrentStatus, SnmpPonHistory, SnmpOnuInventory, SnmpOnuCurrentStatus, SnmpOnuHistory, SnmpOidMappings, SnmpPollingLogs, SnmpCustomerMapping.

Use keys, constraints, indexes, UTC timestamps, parameterised SQL, efficient batch inserts, idempotent retries and separate current/history records. Cleanup history in batches using configurable 90-day retention; never delete inventory/current records as part of cleanup. Provide views/stored procedures. Do not modify existing customer tables without approval. Match verified normalized ONU serial first; OLT/PON/ONU ID secondary because assignments can change. Customer schema will be supplied later.

## Production polling requirements
Configurable interval, timeout and retry limits. GET/GETNEXT/GETBULK as appropriate. Avoid overlapping cycles and excessive concurrency. Cancellation, graceful shutdown, recovery, structured logging, dependency injection, per-instance configuration and logs. Preserve last successful readings on failures; distinguish stale from confirmed offline; never mark all ONUs offline merely because OLT is unreachable.

## Immediate assignment: M04 only
Inspect existing solution and preserve successful connectivity functionality. Create documentation and extend Discovery console with menu:

1. Test SNMP Connection
2. Get OLT System Information
3. Standard OID Walk
4. VSOL Vendor OID Walk
5. Full SNMP Walk
6. Export Results to CSV
7. Search Discovered OIDs
0. Exit

Roots: standard system 1.3.6.1.2.1.1; standard MIB 1.3.6.1.2.1; VSOL enterprise 1.3.6.1.4.1.37950; full 1.3.6.1.

Safe subtree walking: configurable timeout, retries, GETBULK repetitions, maximum results and duration; progress, cancellation, repeated/non-increasing OID detection, subtree boundary and end-of-MIB handling, unsupported OID handling, partial result preservation on failure. Read-only only.

CSV columns: OID, DataType, RawValue, RawHex (where applicable), WalkCategory, SourceIP, CollectedAtUtc. Escape CSV correctly, preserve full instance indexes, timestamp filenames, save to Documents\\VSOL-SNMP-Results\\. Never export credentials.

Maintain OID_MAPPING.md columns: Property, OID, Data Type, Raw Value, Conversion, Unit, Validation Status. Support mappings with actual discovery results, verified MIB or UI comparisons.

## Development rules and current session
Inspect before editing; modular small reviewable changes; avoid unrelated features and dependencies; never change OLT configuration or execute destructive SQL without approval. Build after significant changes and run available tests. Update MODULE_TRACKER.md and CHANGELOG.md. Mark Done only after appropriate validation; distinguish actual hardware tests from simulated tests.

Current session: inspect existing code, record requirements and statuses, implement M04 walk and CSV export, restore/build, run non-interactive tests, update tracker, provide instructions to run enterprise walk against actual OLT, then STOP. Do not implement production Worker or database yet. Next phase starts after actual CSV is reviewed.

Report files created/modified, features, build/test status, module status, outstanding issues and next action.
