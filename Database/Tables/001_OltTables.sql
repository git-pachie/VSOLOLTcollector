-- OLT inventory, current status and history. One row in SnmpOltDevices per collector instance.
IF OBJECT_ID(N'dbo.SnmpOltDevices', N'U') IS NULL
CREATE TABLE dbo.SnmpOltDevices
(
    OltId            int IDENTITY(1,1) NOT NULL CONSTRAINT PK_SnmpOltDevices PRIMARY KEY,
    InstanceName     nvarchar(100) NOT NULL CONSTRAINT UQ_SnmpOltDevices_InstanceName UNIQUE,
    ManagementIp     varchar(45)   NOT NULL,
    Model            nvarchar(100) NULL,
    SysName          nvarchar(200) NULL,
    SysObjectId      nvarchar(200) NULL,
    SerialNumber     nvarchar(64)  NULL,
    MacAddress       varchar(17)   NULL,
    HardwareVersion  nvarchar(100) NULL,
    FirmwareVersion  nvarchar(100) NULL,
    CreatedAtUtc     datetime2(0)  NOT NULL CONSTRAINT DF_SnmpOltDevices_Created DEFAULT SYSUTCDATETIME(),
    UpdatedAtUtc     datetime2(0)  NOT NULL CONSTRAINT DF_SnmpOltDevices_Updated DEFAULT SYSUTCDATETIME()
);
GO

IF OBJECT_ID(N'dbo.SnmpOltCurrentStatus', N'U') IS NULL
CREATE TABLE dbo.SnmpOltCurrentStatus
(
    OltId              int           NOT NULL CONSTRAINT PK_SnmpOltCurrentStatus PRIMARY KEY
                                     CONSTRAINT FK_SnmpOltCurrentStatus_Olt REFERENCES dbo.SnmpOltDevices (OltId),
    LastPollAtUtc      datetime2(0)  NOT NULL,
    LastSuccessAtUtc   datetime2(0)  NULL,
    IsReachable        bit           NOT NULL,
    UptimeTicks        bigint        NULL,  -- sysUpTime: SNMP agent uptime, hundredths of a second
    UptimeTicksRaw     nvarchar(64)  NULL,
    DeviceUptimeSeconds bigint       NULL,  -- device uptime as shown in the web UI
    DeviceUptimeRaw    nvarchar(64)  NULL,
    CpuPercent         decimal(5,2)  NULL,
    MemoryPercent      decimal(5,2)  NULL,
    TemperatureC       decimal(6,2)  NULL,
    TemperatureRaw     nvarchar(64)  NULL,
    PowerSupplyStatus  varchar(32)   NULL,
    LastError          nvarchar(1000) NULL,
    UpdatedAtUtc       datetime2(0)  NOT NULL CONSTRAINT DF_SnmpOltCurrentStatus_Updated DEFAULT SYSUTCDATETIME()
);
GO

IF OBJECT_ID(N'dbo.SnmpOltHistory', N'U') IS NULL
CREATE TABLE dbo.SnmpOltHistory
(
    OltHistoryId   bigint IDENTITY(1,1) NOT NULL CONSTRAINT PK_SnmpOltHistory PRIMARY KEY,
    OltId          int           NOT NULL CONSTRAINT FK_SnmpOltHistory_Olt REFERENCES dbo.SnmpOltDevices (OltId),
    PolledAtUtc    datetime2(0)  NOT NULL,
    IsReachable    bit           NOT NULL,
    UptimeTicks    bigint        NULL,
    DeviceUptimeSeconds bigint   NULL,
    CpuPercent     decimal(5,2)  NULL,
    MemoryPercent  decimal(5,2)  NULL,
    TemperatureC   decimal(6,2)  NULL,
    CONSTRAINT UQ_SnmpOltHistory_OltId_PolledAtUtc UNIQUE (OltId, PolledAtUtc)
);
GO
