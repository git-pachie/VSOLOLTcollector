-- Read-only views for the existing web application.

CREATE OR ALTER VIEW dbo.vw_SnmpOltStatus
AS
SELECT d.OltId, d.InstanceName, d.ManagementIp, d.Model, d.SysName, d.SysObjectId, d.SerialNumber, d.MacAddress,
       d.HardwareVersion, d.FirmwareVersion,
       c.IsReachable, c.LastPollAtUtc, c.LastSuccessAtUtc,
       c.DeviceUptimeSeconds,
       c.UptimeTicks AS AgentUptimeTicks, CAST(c.UptimeTicks / 100 AS bigint) AS AgentUptimeSeconds,
       c.CpuPercent, c.MemoryPercent, c.TemperatureC, c.PowerSupplyStatus, c.LastError
FROM dbo.SnmpOltDevices d
LEFT JOIN dbo.SnmpOltCurrentStatus c ON c.OltId = d.OltId;
GO

CREATE OR ALTER VIEW dbo.vw_SnmpPonStatus
AS
SELECT p.PonPortId, p.OltId, d.InstanceName AS OltInstanceName, p.PonIndex, p.Name,
       c.PolledAtUtc, c.IsStale, c.AdminStatus, c.OperStatus, c.RegisteredOnus, c.OnlineOnus, c.OfflineOnus,
       c.TxPowerDbm, c.InBps, c.OutBps,
       (SELECT COUNT(*) FROM dbo.SnmpOnuInventory i WHERE i.OltId = p.OltId AND i.PonIndex = p.PonIndex) AS KnownOnus
FROM dbo.SnmpPonPorts p
JOIN dbo.SnmpOltDevices d ON d.OltId = p.OltId
LEFT JOIN dbo.SnmpPonCurrentStatus c ON c.PonPortId = p.PonPortId;
GO

-- DisplayStatus: 'Stale' when the last poll could not read this ONU (OLT unreachable or ONU missing from the table);
-- Status keeps the last value the OLT reported. Offline appears only when the OLT reported it.
CREATE OR ALTER VIEW dbo.vw_SnmpOnuStatus
AS
SELECT i.OnuId, i.OltId, d.InstanceName AS OltInstanceName, i.PonIndex, i.OnuIndex, i.SerialNumber,
       i.Name, i.Description, i.Vendor, i.Model, i.MacAddress, i.HardwareVersion, i.FirmwareVersion,
       i.FirstSeenAtUtc, i.LastSeenAtUtc,
       c.PolledAtUtc, c.IsStale,
       CASE WHEN c.OnuId IS NULL THEN 'Unknown' WHEN c.IsStale = 1 THEN 'Stale' ELSE COALESCE(c.Status, 'Unknown') END AS DisplayStatus,
       c.Status, c.LastDisconnectReason,
       c.RxPowerDbm, c.TxPowerDbm, c.OltRxPowerDbm, c.DistanceM, c.TemperatureC, c.VoltageV, c.BiasCurrentMa,
       c.InBps, c.OutBps,
       cm.CustomerRef, cm.CustomerName, cm.MatchedBy AS CustomerMatchedBy,
       (SELECT COUNT(*) FROM dbo.SnmpOnuAlerts a WHERE a.OnuId = i.OnuId AND a.ClearedAtUtc IS NULL) AS ActiveAlertCount
FROM dbo.SnmpOnuInventory i
JOIN dbo.SnmpOltDevices d ON d.OltId = i.OltId
LEFT JOIN dbo.SnmpOnuCurrentStatus c ON c.OnuId = i.OnuId
OUTER APPLY (
    SELECT TOP (1) m.CustomerRef, m.CustomerName, m.MatchedBy
    FROM (
        SELECT cm1.CustomerRef, cm1.CustomerName, 'Serial' AS MatchedBy, 1 AS Priority
        FROM dbo.SnmpCustomerMapping cm1
        WHERE i.SerialNumber IS NOT NULL AND cm1.SerialNumber = i.SerialNumber
        UNION ALL
        SELECT cm2.CustomerRef, cm2.CustomerName, 'Slot', 2
        FROM dbo.SnmpCustomerMapping cm2
        WHERE cm2.SerialNumber IS NULL AND cm2.OltId = i.OltId AND cm2.PonIndex = i.PonIndex AND cm2.OnuIndex = i.OnuIndex
    ) m
    ORDER BY m.Priority
) cm;
GO

CREATE OR ALTER VIEW dbo.vw_SnmpOnuActiveAlerts
AS
SELECT a.OnuAlertId, a.OnuId, i.OltId, i.PonIndex, i.OnuIndex, i.SerialNumber, i.Name,
       a.AlertType, a.Severity, a.Message, a.RaisedAtUtc
FROM dbo.SnmpOnuAlerts a
JOIN dbo.SnmpOnuInventory i ON i.OnuId = a.OnuId
WHERE a.ClearedAtUtc IS NULL;
GO
