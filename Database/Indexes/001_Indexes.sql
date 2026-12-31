-- Serial is the primary ONU identity per OLT (filtered: ONUs without a serial use the slot instead).
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_SnmpOnuInventory_OltId_Serial' AND object_id = OBJECT_ID(N'dbo.SnmpOnuInventory'))
    CREATE UNIQUE INDEX UX_SnmpOnuInventory_OltId_Serial ON dbo.SnmpOnuInventory (OltId, SerialNumber) WHERE SerialNumber IS NOT NULL;
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_SnmpOnuInventory_OltId_Pon_Onu' AND object_id = OBJECT_ID(N'dbo.SnmpOnuInventory'))
    CREATE INDEX IX_SnmpOnuInventory_OltId_Pon_Onu ON dbo.SnmpOnuInventory (OltId, PonIndex, OnuIndex);
GO

-- Retention deletes by date.
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_SnmpOltHistory_PolledAtUtc' AND object_id = OBJECT_ID(N'dbo.SnmpOltHistory'))
    CREATE INDEX IX_SnmpOltHistory_PolledAtUtc ON dbo.SnmpOltHistory (PolledAtUtc);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_SnmpPonHistory_PolledAtUtc' AND object_id = OBJECT_ID(N'dbo.SnmpPonHistory'))
    CREATE INDEX IX_SnmpPonHistory_PolledAtUtc ON dbo.SnmpPonHistory (PolledAtUtc);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_SnmpOnuHistory_PolledAtUtc' AND object_id = OBJECT_ID(N'dbo.SnmpOnuHistory'))
    CREATE INDEX IX_SnmpOnuHistory_PolledAtUtc ON dbo.SnmpOnuHistory (PolledAtUtc);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_SnmpPollingLogs_OltId_StartedAtUtc' AND object_id = OBJECT_ID(N'dbo.SnmpPollingLogs'))
    CREATE INDEX IX_SnmpPollingLogs_OltId_StartedAtUtc ON dbo.SnmpPollingLogs (OltId, StartedAtUtc);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_SnmpPollingLogs_StartedAtUtc' AND object_id = OBJECT_ID(N'dbo.SnmpPollingLogs'))
    CREATE INDEX IX_SnmpPollingLogs_StartedAtUtc ON dbo.SnmpPollingLogs (StartedAtUtc);
GO

-- At most one active alert per ONU and type.
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_SnmpOnuAlerts_Active' AND object_id = OBJECT_ID(N'dbo.SnmpOnuAlerts'))
    CREATE UNIQUE INDEX UX_SnmpOnuAlerts_Active ON dbo.SnmpOnuAlerts (OnuId, AlertType) WHERE ClearedAtUtc IS NULL;
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_SnmpOnuAlerts_ClearedAtUtc' AND object_id = OBJECT_ID(N'dbo.SnmpOnuAlerts'))
    CREATE INDEX IX_SnmpOnuAlerts_ClearedAtUtc ON dbo.SnmpOnuAlerts (ClearedAtUtc) WHERE ClearedAtUtc IS NOT NULL;
GO

-- Notification outbox: pending rows per OLT, and retention by date.
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_SnmpNotifications_Pending' AND object_id = OBJECT_ID(N'dbo.SnmpNotifications'))
    CREATE INDEX IX_SnmpNotifications_Pending ON dbo.SnmpNotifications (OltId, OccurredAtUtc) INCLUDE (LastAttemptAtUtc) WHERE Status = 'Pending';
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_SnmpNotifications_OccurredAtUtc' AND object_id = OBJECT_ID(N'dbo.SnmpNotifications'))
    CREATE INDEX IX_SnmpNotifications_OccurredAtUtc ON dbo.SnmpNotifications (OccurredAtUtc);
GO

-- Customer lookups.
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_SnmpCustomerMapping_Serial' AND object_id = OBJECT_ID(N'dbo.SnmpCustomerMapping'))
    CREATE UNIQUE INDEX UX_SnmpCustomerMapping_Serial ON dbo.SnmpCustomerMapping (SerialNumber) WHERE SerialNumber IS NOT NULL;
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_SnmpCustomerMapping_Slot' AND object_id = OBJECT_ID(N'dbo.SnmpCustomerMapping'))
    CREATE UNIQUE INDEX UX_SnmpCustomerMapping_Slot ON dbo.SnmpCustomerMapping (OltId, PonIndex, OnuIndex) WHERE SerialNumber IS NULL;
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_SnmpCustomerMapping_CustomerRef' AND object_id = OBJECT_ID(N'dbo.SnmpCustomerMapping'))
    CREATE INDEX IX_SnmpCustomerMapping_CustomerRef ON dbo.SnmpCustomerMapping (CustomerRef);
GO
