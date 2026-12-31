-- ONU inventory, current status and history.
-- Identity: normalised serial number first; (OltId, PonIndex, OnuIndex) only when no serial is available,
-- because ONU ID assignments can change when ONUs are re-registered.
IF OBJECT_ID(N'dbo.SnmpOnuInventory', N'U') IS NULL
CREATE TABLE dbo.SnmpOnuInventory
(
    OnuId            int IDENTITY(1,1) NOT NULL CONSTRAINT PK_SnmpOnuInventory PRIMARY KEY,
    OltId            int           NOT NULL CONSTRAINT FK_SnmpOnuInventory_Olt REFERENCES dbo.SnmpOltDevices (OltId),
    SerialNumber     varchar(32)   NULL,
    PonIndex         int           NOT NULL,
    OnuIndex         int           NOT NULL,
    Name             nvarchar(200) NULL,
    Description      nvarchar(400) NULL,
    Vendor           nvarchar(100) NULL,
    Model            nvarchar(100) NULL,
    MacAddress       varchar(17)   NULL,
    HardwareVersion  nvarchar(100) NULL,
    FirmwareVersion  nvarchar(100) NULL,
    FirstSeenAtUtc   datetime2(0)  NOT NULL,
    LastSeenAtUtc    datetime2(0)  NOT NULL
);
GO

IF OBJECT_ID(N'dbo.SnmpOnuCurrentStatus', N'U') IS NULL
CREATE TABLE dbo.SnmpOnuCurrentStatus
(
    OnuId                 int           NOT NULL CONSTRAINT PK_SnmpOnuCurrentStatus PRIMARY KEY
                                        CONSTRAINT FK_SnmpOnuCurrentStatus_Onu REFERENCES dbo.SnmpOnuInventory (OnuId),
    PolledAtUtc           datetime2(0)  NOT NULL,
    IsStale               bit           NOT NULL CONSTRAINT DF_SnmpOnuCurrentStatus_IsStale DEFAULT 0,
    Status                varchar(32)   NULL,
    StatusRaw             nvarchar(64)  NULL,
    LastDisconnectReason  nvarchar(200) NULL,
    RxPowerDbm            decimal(6,2)  NULL,
    RxPowerRaw            nvarchar(64)  NULL,
    TxPowerDbm            decimal(6,2)  NULL,
    TxPowerRaw            nvarchar(64)  NULL,
    OltRxPowerDbm         decimal(6,2)  NULL,
    OltRxPowerRaw         nvarchar(64)  NULL,
    DistanceM             int           NULL,
    TemperatureC          decimal(6,2)  NULL,
    VoltageV              decimal(7,3)  NULL,
    BiasCurrentMa         decimal(9,3)  NULL,
    InOctets              decimal(20,0) NULL,
    OutOctets             decimal(20,0) NULL,
    InBps                 decimal(20,0) NULL,
    OutBps                decimal(20,0) NULL,
    UpdatedAtUtc          datetime2(0)  NOT NULL CONSTRAINT DF_SnmpOnuCurrentStatus_Updated DEFAULT SYSUTCDATETIME()
);
GO

IF OBJECT_ID(N'dbo.SnmpOnuHistory', N'U') IS NULL
CREATE TABLE dbo.SnmpOnuHistory
(
    OnuHistoryId   bigint IDENTITY(1,1) NOT NULL CONSTRAINT PK_SnmpOnuHistory PRIMARY KEY,
    OnuId          int           NOT NULL CONSTRAINT FK_SnmpOnuHistory_Onu REFERENCES dbo.SnmpOnuInventory (OnuId),
    PolledAtUtc    datetime2(0)  NOT NULL,
    Status         varchar(32)   NULL,
    RxPowerDbm     decimal(6,2)  NULL,
    TxPowerDbm     decimal(6,2)  NULL,
    OltRxPowerDbm  decimal(6,2)  NULL,
    DistanceM      int           NULL,
    TemperatureC   decimal(6,2)  NULL,
    VoltageV       decimal(7,3)  NULL,
    BiasCurrentMa  decimal(9,3)  NULL,
    InOctets       decimal(20,0) NULL,
    OutOctets      decimal(20,0) NULL,
    InBps          decimal(20,0) NULL,
    OutBps         decimal(20,0) NULL,
    CONSTRAINT UQ_SnmpOnuHistory_OnuId_PolledAtUtc UNIQUE (OnuId, PolledAtUtc)
);
GO
