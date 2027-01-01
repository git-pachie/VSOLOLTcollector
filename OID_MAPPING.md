# OID mapping — VSOL V1600GT (HW V3.2.2, FW V1.0.1R)

Source: hardware walks on 2026-12-31 against 192.168.111.201 (enterprise walk 11,792 OIDs, MIB-2 walk 1,725 OIDs;
CSVs in `Documents\VSOL-SNMP-Results\`) and two Worker polls stored in SNMPDB. The OLT returns a header row at index
`1.1.1` in its ONU tables whose values are the column names (for example `gOnuOpticalInfoRxPwr`); those names are used
below. The active mappings are in `VSOL.SNMP.Worker\appsettings.json` (`OidMappings`).

Validation status:
- **Verified (GET/walk)**: returned by the device, standard MIB meaning or device column name.
- **Verified (UI)**: value matches the OLT web UI (from the confirmed device facts).
- **Walk**: present in the walk with a device column name; compare a few values with the web UI before relying on them.
- **Candidate**: present, meaning inferred; enabled only where noted.

Index formats:
- ONU tables `1.3.6.1.4.1.37950.1.1.6.1.1.<table>.1.<column>.0.<pon>.<onu>` (`Polling:TableIndexPrefix = "0"`).
- IF-MIB `ifIndex`, resolved through `ifName`: `GPON0/<pon>` is a PON port, `GPON0/<pon>:<onu>` an ONU.

## Other model: VSOL V1600GS (HW V3.1.1, FW V1.1.5)

Checked on 2027-01-01 against a second OLT (1 PON port, 53 ONUs) with read-only GETs and walks. The same OIDs
work; only the ONU index and the ONU interface names differ. Use these two settings in that instance's
`appsettings.json`:

```json
"TableIndexPrefix": "",
"IfNamePattern": "^GPON(?:\\d+/(?<pon>\\d+)(?::(?<onu>\\d+))?|\\d(?<pon>\\d+)ONU(?<onu>\\d+)(?:\\s.*)?)$"
```

The pattern accepts both models, so it is also safe on a V1600GT; `TableIndexPrefix` must match the model.

| Item | V1600GT | V1600GS |
|---|---|---|
| sysDescr | V1600GT | V1600GS |
| sysObjectID | 1.3.6.1.4.1.37950.1.1.5.10.14.1 | 1.3.6.1.4.1.37950.1.1.5.10.14.1 (same) |
| PON port ifName | `GPON0/1` | `GPON0/1` |
| ONU ifName | `GPON0/1:7` | `GPON01ONU7 <ONU name>` (PON 1, ONU 7, then the ONU name) |
| ONU table index | `0.<pon>.<onu>` (`TableIndexPrefix "0"`) | `<pon>.<onu>` (`TableIndexPrefix ""`); `0.<pon>.<onu>` returns noSuchInstance |
| ONU tables `…6.1.1.2.1.*`, `…3.1.*`, `…4.1.*` | present | present, same columns (checked for ONU 1/1 and 1/2: vendor, model, versions, serial, auth info, name, last disconnect reason, temperature, voltage, bias, Tx, Rx) |
| OLT scalars `…5.10.12.5.4/5/7/8.0` | firmware, hardware, MAC, uptime | same meaning (V1.1.5, V3.1.1, MAC, "74 Days …") |
| `…5.10.12.5.9.0` | 59 | 35 (still unconfirmed) |

Values checked by GET only. Before relying on them, compare Rx/Tx and Online/Offline for a few ONUs with the
V1600GS web UI, as was done for the V1600GT.

## OLT

| Property | OID | Data Type | Raw Value | Conversion | Unit | Validation Status |
|---|---|---|---|---|---|---|
| Model | 1.3.6.1.2.1.1.1.0 | OctetString | V1600GT | Text | | Verified (UI) |
| SysObjectId | 1.3.6.1.2.1.1.2.0 | ObjectIdentifier | 1.3.6.1.4.1.37950.1.1.5.10.14.1 | Text | | Verified (GET) |
| SysName | 1.3.6.1.2.1.1.5.0 | OctetString | gpon-olt_2GPON | Text | | Verified (UI) |
| UptimeTicks (agent) | 1.3.6.1.2.1.1.3.0 | TimeTicks | 3594097765 | Integer | 1/100 s | Verified (GET); SNMP agent counter, about 416 days, does not match the UI |
| DeviceUptimeSeconds | 1.3.6.1.4.1.37950.1.1.5.10.12.5.8.0 | OctetString | 10 Days 23 Hours 8 Minutes 21 Seconds | DurationText | s | Walk; matches UI (about 10–11 days) |
| FirmwareVersion | 1.3.6.1.4.1.37950.1.1.5.10.12.5.4.0 | OctetString | V1.0.1R | Text | | Verified (UI) |
| HardwareVersion | 1.3.6.1.4.1.37950.1.1.5.10.12.5.5.0 | OctetString | V3.2.2 | Text | | Verified (UI) |
| MacAddress | 1.3.6.1.4.1.37950.1.1.5.10.12.5.7.0 | OctetString | b4:64:15:e6:81:07 | MacAddress | | Walk (same value at 37950.1.1.5.10.9.4.1.4.0) |
| (software date) | 1.3.6.1.4.1.37950.1.1.5.10.12.5.14.0 | OctetString | 21/04/2025 | not stored | | Verified (UI "Software created") |
| (model) | 1.3.6.1.4.1.37950.1.1.5.10.12.5.15.0 | OctetString | V1600GT | not stored | | Walk |
| (unknown) | 1.3.6.1.4.1.37950.1.1.5.10.12.5.9.0 | Integer32 | 59 | not mapped | | Candidate (possibly temperature or CPU; unconfirmed) |
| SerialNumber, CpuPercent, MemoryPercent, TemperatureC, PowerSupplyStatus | — | | | | | Not found in the walk |

**Uptime investigation (resolved):** sysUpTime is the SNMP agent's counter and does not reset with the device. The
device uptime shown in the web UI is `37950.1.1.5.10.12.5.8.0`. Both are stored (`AgentUptimeSeconds`,
`DeviceUptimeSeconds` in `vw_SnmpOltStatus`). The 32-bit sysUpTime wraps after about 497 days.

## PON ports (IF-MIB, IndexSource = IfIndex)

| Property | OID | Data Type | Raw Value | Conversion | Unit | Validation Status |
|---|---|---|---|---|---|---|
| Name | 1.3.6.1.2.1.31.1.1.1.1 (ifName) | OctetString | GPON0/1 | Text | | Verified (walk) |
| AdminStatus | 1.3.6.1.2.1.2.2.1.7 | Integer32 | 1 | Status 1=Up 2=Down 3=Testing | | Verified (IF-MIB) |
| OperStatus | 1.3.6.1.2.1.2.2.1.8 | Integer32 | 1 | Status (IF-MIB values) | | Verified (IF-MIB) |
| InOctets | 1.3.6.1.2.1.31.1.1.1.6 (ifHCInOctets) | Counter64 | 326831495582 | Integer | octets | Verified (IF-MIB); upstream |
| OutOctets | 1.3.6.1.2.1.31.1.1.1.10 (ifHCOutOctets) | Counter64 | 3708724142440 | Integer | octets | Verified (IF-MIB); downstream |
| RegisteredOnus / OnlineOnus / OfflineOnus | derived | | | count of ONU rows / Status | | Derived each poll from ONU rows (raw value "derived") |
| TxPowerDbm (OLT PON Tx) | — | | | | | Not found in the walk |

## ONUs

| Property | OID (column) | Data Type | Raw Value | Conversion | Unit | Validation Status |
|---|---|---|---|---|---|---|
| SerialNumber | 1.3.6.1.4.1.37950.1.1.6.1.1.4.1.5 | OctetString | MHEGe971c0e9 | GponSerial → MHEGE971C0E9 | | Walk (gOnuDetailInfoSn) |
| Vendor | …4.1.3 | OctetString | MHEG | Text | | Walk (gOnuDetailInfoVendorId) |
| Model | …4.1.14 | OctetString | F670L | Text | | Walk (gOnuDetailInfoEquipmentId) |
| HardwareVersion | …4.1.4 | OctetString | V4.0 | Text | | Candidate (gOnuDetailInfoVersion) |
| FirmwareVersion | …4.1.25 | OctetString | XPONV4.2.2M16 | Text | | Walk (gOnuDetailInfoMainVer) |
| Description | …4.1.24 | OctetString | G_&lt;area&gt;_&lt;customer&gt; | Text | | Walk (gOnuDetailInfoOnuDesc) |
| Name | …1.1.7 | OctetString | G_&lt;area&gt;_&lt;customer&gt; | Text | | Candidate (unnamed; equals description and ifDescr) |
| LastDisconnectReason | …1.1.10 | OctetString | Power Off / Onu Los / N/A | Text; N/A = NULL | | Candidate (unnamed; values self-describing) |
| TemperatureC | …3.1.3 | OctetString | 35.35 | Scaled (text number) | °C | Walk (gOnuOpticalInfoTemp) |
| VoltageV | …3.1.4 | OctetString | 3.28 | Scaled | V | Walk (gOnuOpticalInfoVolt) |
| BiasCurrentMa | …3.1.5 | OctetString | 11.80 | Scaled | mA | Walk (gOnuOpticalInfoBias); some ONUs report 0.00 or 0.20 |
| TxPowerDbm (ONU Tx, 1310 nm) | …3.1.6 | OctetString | 2.58 | Scaled (already dBm) | dBm | Verified (UI): 14 ONUs on PON 1 within 0.27 dBm |
| RxPowerDbm (ONU Rx, 1490 nm) | …3.1.7 | OctetString | -16.16 | Scaled (already dBm) | dBm | Verified (UI): 14 ONUs on PON 1 within 0.17 dBm |
| Status | 1.3.6.1.2.1.2.2.1.8 (ifOperStatus, ONU interface) | Integer32 | 1 / 2 | Status 1=Online 2,7=Offline | | Verified (UI): GPON0/2:1 Online, GPON0/2:2 and :3 Offline |
| InOctets | 1.3.6.1.2.1.31.1.1.1.6 (ONU interface) | Counter64 | 47136166761 | Integer | octets | Walk; received from the ONU (customer upload) |
| OutOctets | 1.3.6.1.2.1.31.1.1.1.10 (ONU interface) | Counter64 | 399572936719 | Integer | octets | Walk; sent to the ONU (customer download) |
| DistanceM | …4.1.9 | Integer32 | 766 / 372 / 340 / 0 | Integer | m | Candidate, **disabled** (unnamed; meaning unconfirmed) |
| (status code) | …1.1.5 | Integer32 | 3 for every online ONU | not mapped | | Candidate (likely phase state; only value 3 seen) |
| OltRxPowerDbm (OLT Rx per ONU) | — | | | | | Not found in the walk |

`…` = `1.3.6.1.4.1.37950.1.1.6.1.1`.

| (auth info, not stored) | …2.1.5 | OctetString | GZTZ42c2f751 | Serial fallback | | Verified (web UI ONU List "Info" column). Used as serial only when the detail serial is empty and the value is a GPON serial |

**ONU tables list only one PON per walk.** The agent's table walks (GETNEXT and GETBULK) return only one PON's ONUs
(PON 1 in our walks), while direct GETs answer for every PON. The Worker therefore uses `Polling:OnuTableAccess = Get`:
it takes the ONU list from IF-MIB `ifName` and reads each ONU's table columns with one GET. Verified on hardware: PON 2
ONUs 2/1–2/3 now have serial and model, matching the web UI.

**Offline ONUs** have an empty detail serial (the registered serial comes from the auth table) and report optical
values as `0.00`; those are stored as NULL with the raw value kept.

**Status verified** against the web UI ONU List for PON 2 (2/1 Online, 2/2 and 2/3 Offline).

## Device quirks

- Two values make whole responses undecodable (an IpAddress value that is not 4 or 16 bytes): after
  `37950.1.1.5.10.33.2.1.0` and after `37950.1.1.6.2.2.8.16.1.10.1.1`. The walker steps past them and reports the
  skipped range. Neither is in a polled column.
- ONU tables are slow on this OLT (about 1 s per request).

## Before relying on Candidate values

Compare 2–3 ONUs in the web UI with `vw_SnmpOnuStatus` at the same time: Rx/Tx power, temperature, ONU status (an
offline ONU should show Offline), hardware version and distance. Update the ValidationStatus in
`appsettings.json`; to enable DistanceM set `"Enabled": true` after confirming its unit.

## Sensitive data in walk CSVs

The enterprise walk CSV contains customer ONU names, OLT login user names and configuration. Treat it as confidential
and do not share it outside the team.
