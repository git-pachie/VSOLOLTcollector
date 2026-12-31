-- PON ports per OLT, current status and history.
IF OBJECT_ID(N'dbo.SnmpPonPorts', N'U') IS NULL
CREATE TABLE dbo.SnmpPonPorts
(
    PonPortId      int IDENTITY(1,1) NOT NULL CONSTRAINT PK_SnmpPonPorts PRIMARY KEY,
    OltId          int           NOT NULL CONSTRAINT FK_SnmpPonPorts_Olt REFERENCES dbo.SnmpOltDevices (OltId),
    PonIndex       int           NOT NULL,
    Name           nvarchar(100) NULL,
    FirstSeenAtUtc datetime2(0)  NOT NULL,
    LastSeenAtUtc  datetime2(0)  NOT NULL,
    CONSTRAINT UQ_SnmpPonPorts_OltId_PonIndex UNIQUE (OltId, PonIndex)
);
GO

IF OBJECT_ID(N'dbo.SnmpPonCurrentStatus', N'U') IS NULL
CREATE TABLE dbo.SnmpPonCurrentStatus
(
    PonPortId        int           NOT NULL CONSTRAINT PK_SnmpPonCurrentStatus PRIMARY KEY
                                   CONSTRAINT FK_SnmpPonCurrentStatus_Pon REFERENCES dbo.SnmpPonPorts (PonPortId),
    PolledAtUtc      datetime2(0)  NOT NULL,
    IsStale          bit           NOT NULL CONSTRAINT DF_SnmpPonCurrentStatus_IsStale DEFAULT 0,
    AdminStatus      varchar(32)   NULL,
    OperStatus       varchar(32)   NULL,
    RegisteredOnus   int           NULL,
    OnlineOnus       int           NULL,
    OfflineOnus      int           NULL,
    TxPowerDbm       decimal(6,2)  NULL,
    TxPowerRaw       nvarchar(64)  NULL,
    InOctets         decimal(20,0) NULL,
    OutOctets        decimal(20,0) NULL,
    InBps            decimal(20,0) NULL,
    OutBps           decimal(20,0) NULL,
    UpdatedAtUtc     datetime2(0)  NOT NULL CONSTRAINT DF_SnmpPonCurrentStatus_Updated DEFAULT SYSUTCDATETIME()
);
GO

IF OBJECT_ID(N'dbo.SnmpPonHistory', N'U') IS NULL
CREATE TABLE dbo.SnmpPonHistory
(
    PonHistoryId    bigint IDENTITY(1,1) NOT NULL CONSTRAINT PK_SnmpPonHistory PRIMARY KEY,
    PonPortId       int           NOT NULL CONSTRAINT FK_SnmpPonHistory_Pon REFERENCES dbo.SnmpPonPorts (PonPortId),
    PolledAtUtc     datetime2(0)  NOT NULL,
    OperStatus      varchar(32)   NULL,
    RegisteredOnus  int           NULL,
    OnlineOnus      int           NULL,
    OfflineOnus     int           NULL,
    TxPowerDbm      decimal(6,2)  NULL,
    InOctets        decimal(20,0) NULL,
    OutOctets       decimal(20,0) NULL,
    InBps           decimal(20,0) NULL,
    OutBps          decimal(20,0) NULL,
    CONSTRAINT UQ_SnmpPonHistory_PonPortId_PolledAtUtc UNIQUE (PonPortId, PolledAtUtc)
);
GO
