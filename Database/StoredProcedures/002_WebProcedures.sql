-- Read procedures for the existing web application, plus customer mapping maintenance.

CREATE OR ALTER PROCEDURE dbo.usp_SnmpGetOltStatus
    @OltId int = NULL
AS
BEGIN
    SET NOCOUNT ON;
    SELECT * FROM dbo.vw_SnmpOltStatus WHERE @OltId IS NULL OR OltId = @OltId ORDER BY InstanceName;
END;
GO

CREATE OR ALTER PROCEDURE dbo.usp_SnmpGetOnuStatus
    @OltId int = NULL,
    @PonIndex int = NULL,
    @SerialNumber nvarchar(100) = NULL,
    @CustomerRef nvarchar(100) = NULL
AS
BEGIN
    SET NOCOUNT ON;
    DECLARE @Serial varchar(32) = dbo.fn_SnmpNormalizeSerial(@SerialNumber);
    SELECT *
    FROM dbo.vw_SnmpOnuStatus
    WHERE (@OltId IS NULL OR OltId = @OltId)
      AND (@PonIndex IS NULL OR PonIndex = @PonIndex)
      AND (@Serial IS NULL OR SerialNumber = @Serial)
      AND (@CustomerRef IS NULL OR CustomerRef = @CustomerRef)
    ORDER BY OltId, PonIndex, OnuIndex;
END;
GO

-- History for one ONU, oldest first. The range is limited to 92 days per call.
CREATE OR ALTER PROCEDURE dbo.usp_SnmpGetOnuHistory
    @OnuId int,
    @FromUtc datetime2(0),
    @ToUtc datetime2(0)
AS
BEGIN
    SET NOCOUNT ON;
    IF @FromUtc IS NULL OR @ToUtc IS NULL OR @ToUtc < @FromUtc THROW 50010, 'FromUtc and ToUtc are required and ToUtc must not be before FromUtc.', 1;
    IF DATEDIFF(DAY, @FromUtc, @ToUtc) > 92 THROW 50011, 'Range is limited to 92 days.', 1;
    SELECT h.OnuId, h.PolledAtUtc, h.Status, h.RxPowerDbm, h.TxPowerDbm, h.OltRxPowerDbm, h.DistanceM, h.TemperatureC,
           h.VoltageV, h.BiasCurrentMa, h.InBps, h.OutBps
    FROM dbo.SnmpOnuHistory h
    WHERE h.OnuId = @OnuId AND h.PolledAtUtc >= @FromUtc AND h.PolledAtUtc <= @ToUtc
    ORDER BY h.PolledAtUtc;
END;
GO

CREATE OR ALTER PROCEDURE dbo.usp_SnmpGetActiveAlerts
    @OltId int = NULL
AS
BEGIN
    SET NOCOUNT ON;
    SELECT * FROM dbo.vw_SnmpOnuActiveAlerts WHERE @OltId IS NULL OR OltId = @OltId ORDER BY RaisedAtUtc DESC;
END;
GO

-- Links an ONU to a customer. Pass @SerialNumber (preferred, normalised here), or @OltId + @PonIndex + @OnuIndex.
CREATE OR ALTER PROCEDURE dbo.usp_SnmpSetCustomerMapping
    @SerialNumber nvarchar(100) = NULL,
    @OltId int = NULL,
    @PonIndex int = NULL,
    @OnuIndex int = NULL,
    @CustomerRef nvarchar(100),
    @CustomerName nvarchar(200) = NULL,
    @Notes nvarchar(400) = NULL
AS
BEGIN
    SET NOCOUNT ON; SET XACT_ABORT ON;
    DECLARE @Serial varchar(32) = dbo.fn_SnmpNormalizeSerial(@SerialNumber);
    IF NULLIF(LTRIM(RTRIM(@CustomerRef)), N'') IS NULL THROW 50020, 'CustomerRef is required.', 1;
    IF @Serial IS NULL AND (@OltId IS NULL OR @PonIndex IS NULL OR @OnuIndex IS NULL)
        THROW 50021, 'Provide SerialNumber, or OltId, PonIndex and OnuIndex.', 1;

    BEGIN TRAN;
    IF @Serial IS NOT NULL
    BEGIN
        UPDATE dbo.SnmpCustomerMapping WITH (UPDLOCK, HOLDLOCK)
        SET CustomerRef = @CustomerRef, CustomerName = @CustomerName, Notes = @Notes, UpdatedAtUtc = SYSUTCDATETIME()
        WHERE SerialNumber = @Serial;
        IF @@ROWCOUNT = 0
            INSERT dbo.SnmpCustomerMapping (SerialNumber, CustomerRef, CustomerName, Notes) VALUES (@Serial, @CustomerRef, @CustomerName, @Notes);
    END
    ELSE
    BEGIN
        UPDATE dbo.SnmpCustomerMapping WITH (UPDLOCK, HOLDLOCK)
        SET CustomerRef = @CustomerRef, CustomerName = @CustomerName, Notes = @Notes, UpdatedAtUtc = SYSUTCDATETIME()
        WHERE SerialNumber IS NULL AND OltId = @OltId AND PonIndex = @PonIndex AND OnuIndex = @OnuIndex;
        IF @@ROWCOUNT = 0
            INSERT dbo.SnmpCustomerMapping (OltId, PonIndex, OnuIndex, CustomerRef, CustomerName, Notes)
            VALUES (@OltId, @PonIndex, @OnuIndex, @CustomerRef, @CustomerName, @Notes);
    END
    COMMIT;
END;
GO
