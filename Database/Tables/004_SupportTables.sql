-- OID mappings in use, polling log, customer mapping and ONU alerts.
IF OBJECT_ID(N'dbo.SnmpOidMappings', N'U') IS NULL
CREATE TABLE dbo.SnmpOidMappings
(
    OidMappingId      int IDENTITY(1,1) NOT NULL CONSTRAINT PK_SnmpOidMappings PRIMARY KEY,
    OltId             int           NOT NULL CONSTRAINT FK_SnmpOidMappings_Olt REFERENCES dbo.SnmpOltDevices (OltId),
    Scope             varchar(10)   NOT NULL CONSTRAINT CK_SnmpOidMappings_Scope CHECK (Scope IN ('Olt','Pon','Onu')),
    Property          varchar(50)   NOT NULL,
    Oid               varchar(200)  NOT NULL,
    Conversion        varchar(30)   NOT NULL,
    Scale             decimal(18,6) NOT NULL,
    Offset            decimal(18,6) NOT NULL,
    Unit              nvarchar(20)  NULL,
    ValidationStatus  nvarchar(50)  NOT NULL,
    Enabled           bit           NOT NULL,
    Notes             nvarchar(400) NULL,
    UpdatedAtUtc      datetime2(0)  NOT NULL CONSTRAINT DF_SnmpOidMappings_Updated DEFAULT SYSUTCDATETIME(),
    CONSTRAINT UQ_SnmpOidMappings_OltId_Scope_Property UNIQUE (OltId, Scope, Property)
);
GO

IF OBJECT_ID(N'dbo.SnmpPollingLogs', N'U') IS NULL
CREATE TABLE dbo.SnmpPollingLogs
(
    PollingLogId    bigint IDENTITY(1,1) NOT NULL CONSTRAINT PK_SnmpPollingLogs PRIMARY KEY,
    OltId           int           NOT NULL CONSTRAINT FK_SnmpPollingLogs_Olt REFERENCES dbo.SnmpOltDevices (OltId),
    StartedAtUtc    datetime2(3)  NOT NULL,
    CompletedAtUtc  datetime2(3)  NOT NULL,
    DurationMs      AS CAST(DATEDIFF(MILLISECOND, StartedAtUtc, CompletedAtUtc) AS int),
    Outcome         varchar(20)   NOT NULL CONSTRAINT CK_SnmpPollingLogs_Outcome CHECK (Outcome IN ('Success','Partial','Unreachable','Failed')),
    PonCount        int           NULL,
    OnuCount        int           NULL,
    RequestCount    int           NOT NULL,
    Message         nvarchar(1000) NULL
);
GO

-- Links ONUs to customers in the existing web application without changing its tables.
-- Match by normalised serial first; (OltId, PonIndex, OnuIndex) is the fallback for ONUs without a serial.
IF OBJECT_ID(N'dbo.SnmpCustomerMapping', N'U') IS NULL
CREATE TABLE dbo.SnmpCustomerMapping
(
    CustomerMappingId  int IDENTITY(1,1) NOT NULL CONSTRAINT PK_SnmpCustomerMapping PRIMARY KEY,
    SerialNumber       varchar(32)   NULL,
    OltId              int           NULL CONSTRAINT FK_SnmpCustomerMapping_Olt REFERENCES dbo.SnmpOltDevices (OltId),
    PonIndex           int           NULL,
    OnuIndex           int           NULL,
    CustomerRef        nvarchar(100) NOT NULL,
    CustomerName       nvarchar(200) NULL,
    Notes              nvarchar(400) NULL,
    CreatedAtUtc       datetime2(0)  NOT NULL CONSTRAINT DF_SnmpCustomerMapping_Created DEFAULT SYSUTCDATETIME(),
    UpdatedAtUtc       datetime2(0)  NOT NULL CONSTRAINT DF_SnmpCustomerMapping_Updated DEFAULT SYSUTCDATETIME(),
    CONSTRAINT CK_SnmpCustomerMapping_Key CHECK (
        SerialNumber IS NOT NULL OR (OltId IS NOT NULL AND PonIndex IS NOT NULL AND OnuIndex IS NOT NULL))
);
GO

IF OBJECT_ID(N'dbo.SnmpOnuAlerts', N'U') IS NULL
CREATE TABLE dbo.SnmpOnuAlerts
(
    OnuAlertId    bigint IDENTITY(1,1) NOT NULL CONSTRAINT PK_SnmpOnuAlerts PRIMARY KEY,
    OnuId         int           NOT NULL CONSTRAINT FK_SnmpOnuAlerts_Onu REFERENCES dbo.SnmpOnuInventory (OnuId),
    AlertType     varchar(50)   NOT NULL,
    Severity      varchar(20)   NOT NULL,
    Message       nvarchar(400) NOT NULL,
    RaisedAtUtc   datetime2(0)  NOT NULL,
    ClearedAtUtc  datetime2(0)  NULL
);
GO
