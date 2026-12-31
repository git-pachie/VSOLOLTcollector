# Database schema — SNMPDB

SQL Server 2016 or later (JSON functions are used). Deployed and tested on SQL Server 2022 (compatibility level 160).
Scripts are in `Database\` and are applied by `Database\Deployment\Deploy-Database.ps1` in the order Tables, Indexes,
Views, StoredProcedures. Every script can be re-run: tables and indexes are created only if missing, views and
procedures use `CREATE OR ALTER`. Nothing is dropped and no data is deleted by deployment.

All timestamps are UTC (`datetime2`). Raw SNMP values are stored next to converted values (`...Raw` columns) so
conversions can be audited. Unavailable values are `NULL`, never 0.

## Tables

| Table | Purpose | Key |
|---|---|---|
| SnmpOltDevices | One row per collector instance (OLT): model, names, versions, MAC | OltId; InstanceName unique |
| SnmpOltCurrentStatus | Latest OLT reading; reachability, agent uptime (sysUpTime), device uptime, last error | OltId |
| SnmpOltHistory | One row per poll | (OltId, PolledAtUtc) unique |
| SnmpPonPorts | PON ports per OLT | (OltId, PonIndex) unique |
| SnmpPonCurrentStatus | Latest PON status, ONU counts, octet counters, calculated bps, IsStale | PonPortId |
| SnmpPonHistory | One row per PON per poll | (PonPortId, PolledAtUtc) unique |
| SnmpOnuInventory | ONU identity and descriptive fields | OnuId; (OltId, SerialNumber) unique when serial known |
| SnmpOnuCurrentStatus | Latest ONU status, optical readings, counters, bps, IsStale | OnuId |
| SnmpOnuHistory | One row per ONU per poll | (OnuId, PolledAtUtc) unique |
| SnmpOidMappings | OID mappings in use per instance (synced from Worker configuration at start) | (OltId, Scope, Property) unique |
| SnmpPollingLogs | One row per polling cycle: outcome, counts, requests, duration, message | PollingLogId |
| SnmpCustomerMapping | Links ONUs to customers of the existing web application | Serial unique; slot unique when no serial |
| SnmpOnuAlerts | Alert history; active alerts have ClearedAtUtc NULL | One active alert per (OnuId, AlertType) |
| SnmpNotifications | E-mail outbox: one row per alert raised/cleared and per OLT unreachable/reachable change. Status Pending, Sent, Skipped or Expired | NotificationId |

### Notifications

`usp_SnmpSaveOnuPoll` queues a row whenever it raises or clears an alert; `usp_SnmpSaveOltPoll` queues `OltUnreachable`
Raised/Cleared when reachability changes (and when the very first poll fails). Only state changes are queued, so retried
saves add nothing. Rows are queued even when e-mail is off; the Worker sends Pending rows when `Notifications:Enabled`
is true, and marks rows older than `Notifications:MaxAgeHours` Expired instead of sending them.

### ONU identity

1. The normalised serial (`VSOL1234ABCD` form) identifies an ONU. If the ONU is re-registered under another ONU ID, the
   same inventory row is updated with the new PonIndex/OnuIndex.
2. ONUs without a readable serial are identified by (OltId, PonIndex, OnuIndex). When their serial becomes known, the
   same row adopts it.

### Current versus history, stale versus offline

- Current-status rows only move forward in time (`PolledAtUtc` must increase), so a retried save cannot overwrite newer data.
- History rows are unique per row and `PolledAtUtc`; a retried save inserts nothing twice.
- When the OLT is unreachable, or a table walk does not complete, rows keep their last readings and get `IsStale = 1`.
  `Status` is never changed to Offline for this reason. Offline is stored only when the OLT reports it.
- ONUs missing from a successful poll are also marked stale.
- `InBps`/`OutBps` = octet difference × 8 / seconds since the previous successful reading. A counter decrease (reset)
  gives NULL instead of a negative or huge value.

## Views (read by the web application)

| View | Content |
|---|---|
| vw_SnmpOltStatus | OLT inventory and current status. `DeviceUptimeSeconds` is the uptime shown in the web UI; `AgentUptimeSeconds` is sysUpTime |
| vw_SnmpPonStatus | PON ports with status, ONU counts, bandwidth, stale flag, known ONU count |
| vw_SnmpOnuStatus | ONU inventory + current status + customer (serial match first, then slot) + active alert count. `DisplayStatus` is `Stale` when the last poll could not read the ONU |
| vw_SnmpOnuActiveAlerts | Active alerts with ONU identity |

## Stored procedures

Collector (called by VSOL.SNMP.Worker; all idempotent):

| Procedure | Purpose |
|---|---|
| usp_SnmpEnsureOlt | Register or find the instance's OLT row; returns OltId |
| usp_SnmpSyncOidMappings | Upsert mappings in use; mappings removed from configuration are disabled, not deleted |
| usp_SnmpSaveOltPoll | Save OLT reading or unreachable state (marks PON/ONU stale when unreachable) |
| usp_SnmpSavePonPoll | Save PON rows from a JSON array |
| usp_SnmpSaveOnuPoll | Save ONU rows and their current alerts from a JSON array |
| usp_SnmpMarkStale | Mark PON or ONU rows stale after a failed table walk |
| usp_SnmpLogPoll | Write the polling log row |
| usp_SnmpCleanupHistory | Delete one batch of history, polling logs, cleared alerts and notifications older than the retention days |
| usp_SnmpGetPendingNotifications @OltId, @RetryBeforeUtc, @MaxRows | Pending notifications with ONU identity and latest reading |
| usp_SnmpUpdateNotifications @OltId, @Ids, @Outcome, @AttemptAtUtc, @Error | Mark notifications Sent, Skipped, Expired, or Retry (stays Pending) |

Web application:

| Procedure | Purpose |
|---|---|
| usp_SnmpGetOltStatus @OltId | OLT status |
| usp_SnmpGetOnuStatus @OltId, @PonIndex, @SerialNumber, @CustomerRef | ONU status with filters (serial normalised) |
| usp_SnmpGetOnuHistory @OnuId, @FromUtc, @ToUtc | ONU history, at most 92 days per call |
| usp_SnmpGetActiveAlerts @OltId | Active alerts |
| usp_SnmpSetCustomerMapping | Link an ONU (by serial, or by OltId + PonIndex + OnuIndex) to a CustomerRef |

Function: `fn_SnmpNormalizeSerial` applies the same serial rules as the C# `SerialNormalizer` (tested for parity).

## Retention

The Worker calls `usp_SnmpCleanupHistory` every `Retention:RunIntervalHours` (default 24) with `Retention:HistoryDays`
(default 90) and `Retention:BatchSize` (default 5000), repeating until a batch deletes nothing. It deletes from
SnmpOnuHistory, SnmpPonHistory, SnmpOltHistory, SnmpPollingLogs, cleared SnmpOnuAlerts and SnmpNotifications only. Inventory, current status,
mappings and customer mapping are never deleted.

## Customer tables

The existing customer schema has not been supplied, so no existing table is modified. `SnmpCustomerMapping.CustomerRef`
holds the web application's customer key; the web application joins `vw_SnmpOnuStatus.CustomerRef` to its own table.
