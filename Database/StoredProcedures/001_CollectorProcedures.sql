-- Procedures called by VSOL.SNMP.Worker. All saves are idempotent for the same OLT and @PolledAtUtc.

CREATE OR ALTER PROCEDURE dbo.usp_SnmpEnsureOlt
    @InstanceName nvarchar(100),
    @ManagementIp varchar(45),
    @OltId int OUTPUT
AS
BEGIN
    SET NOCOUNT ON; SET XACT_ABORT ON;
    BEGIN TRAN;
    SELECT @OltId = OltId FROM dbo.SnmpOltDevices WITH (UPDLOCK, HOLDLOCK) WHERE InstanceName = @InstanceName;
    IF @OltId IS NULL
    BEGIN
        INSERT dbo.SnmpOltDevices (InstanceName, ManagementIp) VALUES (@InstanceName, @ManagementIp);
        SET @OltId = CAST(SCOPE_IDENTITY() AS int);
    END
    ELSE
        UPDATE dbo.SnmpOltDevices SET ManagementIp = @ManagementIp, UpdatedAtUtc = SYSUTCDATETIME()
        WHERE OltId = @OltId AND ManagementIp <> @ManagementIp;
    COMMIT;
END;
GO

-- Records which mappings this instance uses. Mappings no longer in configuration are disabled, not deleted.
CREATE OR ALTER PROCEDURE dbo.usp_SnmpSyncOidMappings
    @OltId int,
    @Mappings nvarchar(max)
AS
BEGIN
    SET NOCOUNT ON; SET XACT_ABORT ON;
    DECLARE @Source TABLE (Scope varchar(10), Property varchar(50), Oid varchar(200), Conversion varchar(30), Scale decimal(18,6),
        Offset decimal(18,6), Unit nvarchar(20), ValidationStatus nvarchar(50), Enabled bit, Notes nvarchar(400), PRIMARY KEY (Scope, Property));

    INSERT @Source
    SELECT Scope, Property, Oid, Conversion, Scale, Offset, Unit, ValidationStatus, Enabled, Notes
    FROM (
        SELECT j.*, ROW_NUMBER() OVER (PARTITION BY j.Scope, j.Property ORDER BY j.Enabled DESC) AS rn
        FROM OPENJSON(@Mappings) WITH (
            Scope varchar(10) '$.Scope', Property varchar(50) '$.Property', Oid varchar(200) '$.Oid',
            Conversion varchar(30) '$.Conversion', Scale decimal(18,6) '$.Scale', Offset decimal(18,6) '$.Offset',
            Unit nvarchar(20) '$.Unit', ValidationStatus nvarchar(50) '$.ValidationStatus', Enabled bit '$.Enabled',
            Notes nvarchar(400) '$.Notes') j
    ) x
    WHERE rn = 1;

    BEGIN TRAN;
    UPDATE m SET Oid = s.Oid, Conversion = s.Conversion, Scale = s.Scale, Offset = s.Offset, Unit = s.Unit,
        ValidationStatus = s.ValidationStatus, Enabled = s.Enabled, Notes = s.Notes, UpdatedAtUtc = SYSUTCDATETIME()
    FROM dbo.SnmpOidMappings m JOIN @Source s ON s.Scope = m.Scope AND s.Property = m.Property
    WHERE m.OltId = @OltId;

    INSERT dbo.SnmpOidMappings (OltId, Scope, Property, Oid, Conversion, Scale, Offset, Unit, ValidationStatus, Enabled, Notes)
    SELECT @OltId, s.Scope, s.Property, s.Oid, s.Conversion, s.Scale, s.Offset, s.Unit, s.ValidationStatus, s.Enabled, s.Notes
    FROM @Source s
    WHERE NOT EXISTS (SELECT 1 FROM dbo.SnmpOidMappings m WHERE m.OltId = @OltId AND m.Scope = s.Scope AND m.Property = s.Property);

    UPDATE m SET Enabled = 0, UpdatedAtUtc = SYSUTCDATETIME()
    FROM dbo.SnmpOidMappings m
    WHERE m.OltId = @OltId AND m.Enabled = 1
      AND NOT EXISTS (SELECT 1 FROM @Source s WHERE s.Scope = m.Scope AND s.Property = m.Property);
    COMMIT;
END;
GO

-- @Values is a JSON object of converted values ("Model", "UptimeTicks", ...) and raw values ("UptimeTicksRaw", ...).
-- When the OLT is unreachable the last readings are kept and all PON and ONU rows are marked stale.
CREATE OR ALTER PROCEDURE dbo.usp_SnmpSaveOltPoll
    @OltId int,
    @PolledAtUtc datetime2(0),
    @IsReachable bit,
    @Values nvarchar(max),
    @Error nvarchar(1000)
AS
BEGIN
    SET NOCOUNT ON; SET XACT_ABORT ON;
    DECLARE @Model nvarchar(100), @SysName nvarchar(200), @SysObjectId nvarchar(200), @SerialNumber nvarchar(64),
        @MacAddress varchar(17), @HardwareVersion nvarchar(100), @FirmwareVersion nvarchar(100),
        @UptimeTicks bigint, @UptimeTicksRaw nvarchar(64), @DeviceUptimeSeconds bigint, @DeviceUptimeRaw nvarchar(64),
        @CpuPercent decimal(5,2), @MemoryPercent decimal(5,2),
        @TemperatureC decimal(6,2), @TemperatureRaw nvarchar(64), @PowerSupplyStatus varchar(32);

    SELECT @Model = Model, @SysName = SysName, @SysObjectId = SysObjectId, @SerialNumber = SerialNumber,
        @MacAddress = MacAddress, @HardwareVersion = HardwareVersion, @FirmwareVersion = FirmwareVersion,
        @UptimeTicks = UptimeTicks, @UptimeTicksRaw = UptimeTicksRaw,
        @DeviceUptimeSeconds = DeviceUptimeSeconds, @DeviceUptimeRaw = DeviceUptimeSecondsRaw,
        @CpuPercent = CpuPercent, @MemoryPercent = MemoryPercent,
        @TemperatureC = TemperatureC, @TemperatureRaw = TemperatureCRaw, @PowerSupplyStatus = PowerSupplyStatus
    FROM OPENJSON(ISNULL(@Values, N'{}')) WITH (
        Model nvarchar(100) '$.Model', SysName nvarchar(200) '$.SysName', SysObjectId nvarchar(200) '$.SysObjectId',
        SerialNumber nvarchar(64) '$.SerialNumber', MacAddress varchar(17) '$.MacAddress',
        HardwareVersion nvarchar(100) '$.HardwareVersion', FirmwareVersion nvarchar(100) '$.FirmwareVersion',
        UptimeTicks bigint '$.UptimeTicks', UptimeTicksRaw nvarchar(64) '$.UptimeTicksRaw',
        DeviceUptimeSeconds bigint '$.DeviceUptimeSeconds', DeviceUptimeSecondsRaw nvarchar(64) '$.DeviceUptimeSecondsRaw',
        CpuPercent decimal(5,2) '$.CpuPercent', MemoryPercent decimal(5,2) '$.MemoryPercent',
        TemperatureC decimal(6,2) '$.TemperatureC', TemperatureCRaw nvarchar(64) '$.TemperatureCRaw',
        PowerSupplyStatus varchar(32) '$.PowerSupplyStatus');

    DECLARE @PrevReachable bit, @PrevPollAtUtc datetime2(0);

    BEGIN TRAN;
    SELECT @PrevReachable = IsReachable, @PrevPollAtUtc = LastPollAtUtc
    FROM dbo.SnmpOltCurrentStatus WITH (UPDLOCK, HOLDLOCK) WHERE OltId = @OltId;

    IF @IsReachable = 1
        UPDATE dbo.SnmpOltDevices
        SET Model = COALESCE(@Model, Model), SysName = COALESCE(@SysName, SysName), SysObjectId = COALESCE(@SysObjectId, SysObjectId),
            SerialNumber = COALESCE(@SerialNumber, SerialNumber), MacAddress = COALESCE(@MacAddress, MacAddress),
            HardwareVersion = COALESCE(@HardwareVersion, HardwareVersion), FirmwareVersion = COALESCE(@FirmwareVersion, FirmwareVersion),
            UpdatedAtUtc = SYSUTCDATETIME()
        WHERE OltId = @OltId;

    IF EXISTS (SELECT 1 FROM dbo.SnmpOltCurrentStatus WHERE OltId = @OltId)
        UPDATE dbo.SnmpOltCurrentStatus
        SET LastPollAtUtc = @PolledAtUtc,
            IsReachable = @IsReachable,
            LastSuccessAtUtc = CASE WHEN @IsReachable = 1 THEN @PolledAtUtc ELSE LastSuccessAtUtc END,
            UptimeTicks = CASE WHEN @IsReachable = 1 THEN @UptimeTicks ELSE UptimeTicks END,
            UptimeTicksRaw = CASE WHEN @IsReachable = 1 THEN @UptimeTicksRaw ELSE UptimeTicksRaw END,
            DeviceUptimeSeconds = CASE WHEN @IsReachable = 1 THEN @DeviceUptimeSeconds ELSE DeviceUptimeSeconds END,
            DeviceUptimeRaw = CASE WHEN @IsReachable = 1 THEN @DeviceUptimeRaw ELSE DeviceUptimeRaw END,
            CpuPercent = CASE WHEN @IsReachable = 1 THEN @CpuPercent ELSE CpuPercent END,
            MemoryPercent = CASE WHEN @IsReachable = 1 THEN @MemoryPercent ELSE MemoryPercent END,
            TemperatureC = CASE WHEN @IsReachable = 1 THEN @TemperatureC ELSE TemperatureC END,
            TemperatureRaw = CASE WHEN @IsReachable = 1 THEN @TemperatureRaw ELSE TemperatureRaw END,
            PowerSupplyStatus = CASE WHEN @IsReachable = 1 THEN @PowerSupplyStatus ELSE PowerSupplyStatus END,
            LastError = @Error,
            UpdatedAtUtc = SYSUTCDATETIME()
        WHERE OltId = @OltId AND LastPollAtUtc < @PolledAtUtc;
    ELSE
        INSERT dbo.SnmpOltCurrentStatus (OltId, LastPollAtUtc, LastSuccessAtUtc, IsReachable, UptimeTicks, UptimeTicksRaw,
            DeviceUptimeSeconds, DeviceUptimeRaw, CpuPercent, MemoryPercent, TemperatureC, TemperatureRaw, PowerSupplyStatus, LastError)
        VALUES (@OltId, @PolledAtUtc, CASE WHEN @IsReachable = 1 THEN @PolledAtUtc END, @IsReachable, @UptimeTicks, @UptimeTicksRaw,
            @DeviceUptimeSeconds, @DeviceUptimeRaw, @CpuPercent, @MemoryPercent, @TemperatureC, @TemperatureRaw, @PowerSupplyStatus, @Error);

    IF NOT EXISTS (SELECT 1 FROM dbo.SnmpOltHistory WHERE OltId = @OltId AND PolledAtUtc = @PolledAtUtc)
        INSERT dbo.SnmpOltHistory (OltId, PolledAtUtc, IsReachable, UptimeTicks, DeviceUptimeSeconds, CpuPercent, MemoryPercent, TemperatureC)
        VALUES (@OltId, @PolledAtUtc, @IsReachable, @UptimeTicks, @DeviceUptimeSeconds, @CpuPercent, @MemoryPercent, @TemperatureC);

    IF @IsReachable = 0
    BEGIN
        UPDATE c SET IsStale = 1, UpdatedAtUtc = SYSUTCDATETIME()
        FROM dbo.SnmpPonCurrentStatus c JOIN dbo.SnmpPonPorts p ON p.PonPortId = c.PonPortId
        WHERE p.OltId = @OltId AND c.IsStale = 0;
        UPDATE c SET IsStale = 1, UpdatedAtUtc = SYSUTCDATETIME()
        FROM dbo.SnmpOnuCurrentStatus c JOIN dbo.SnmpOnuInventory i ON i.OnuId = c.OnuId
        WHERE i.OltId = @OltId AND c.IsStale = 0;
    END

    -- Notification when reachability changes, or when the very first poll fails. A retry of the same poll adds nothing.
    IF (@PrevPollAtUtc IS NULL AND @IsReachable = 0)
       OR (@PrevPollAtUtc < @PolledAtUtc AND @PrevReachable <> @IsReachable)
        INSERT dbo.SnmpNotifications (OltId, EventType, AlertType, Severity, Message, OccurredAtUtc)
        VALUES (@OltId, CASE WHEN @IsReachable = 0 THEN 'Raised' ELSE 'Cleared' END, 'OltUnreachable', 'Critical',
            CASE WHEN @IsReachable = 0 THEN LEFT(N'OLT did not answer SNMP. ' + ISNULL(@Error, N''), 400)
                 ELSE N'OLT answers SNMP again.' END,
            @PolledAtUtc);
    COMMIT;
END;
GO

-- @Ports: JSON array of { PonIndex, Name, AdminStatus, OperStatus, RegisteredOnus, OnlineOnus, OfflineOnus,
-- TxPowerDbm, TxPowerDbmRaw, InOctets, OutOctets }. Ports missing from the poll are marked stale.
CREATE OR ALTER PROCEDURE dbo.usp_SnmpSavePonPoll
    @OltId int,
    @PolledAtUtc datetime2(0),
    @Ports nvarchar(max)
AS
BEGIN
    SET NOCOUNT ON; SET XACT_ABORT ON;
    DECLARE @Rows TABLE (PonIndex int PRIMARY KEY, PonPortId int NULL, Name nvarchar(100), AdminStatus varchar(32), OperStatus varchar(32),
        RegisteredOnus int, OnlineOnus int, OfflineOnus int, TxPowerDbm decimal(6,2), TxPowerRaw nvarchar(64),
        InOctets decimal(20,0), OutOctets decimal(20,0));

    INSERT @Rows (PonIndex, Name, AdminStatus, OperStatus, RegisteredOnus, OnlineOnus, OfflineOnus, TxPowerDbm, TxPowerRaw, InOctets, OutOctets)
    SELECT PonIndex, MAX(Name), MAX(AdminStatus), MAX(OperStatus), MAX(RegisteredOnus), MAX(OnlineOnus), MAX(OfflineOnus),
        MAX(TxPowerDbm), MAX(TxPowerRaw), MAX(InOctets), MAX(OutOctets)
    FROM OPENJSON(@Ports) WITH (
        PonIndex int '$.PonIndex', Name nvarchar(100) '$.Name', AdminStatus varchar(32) '$.AdminStatus', OperStatus varchar(32) '$.OperStatus',
        RegisteredOnus int '$.RegisteredOnus', OnlineOnus int '$.OnlineOnus', OfflineOnus int '$.OfflineOnus',
        TxPowerDbm decimal(6,2) '$.TxPowerDbm', TxPowerRaw nvarchar(64) '$.TxPowerDbmRaw',
        InOctets decimal(20,0) '$.InOctets', OutOctets decimal(20,0) '$.OutOctets')
    WHERE PonIndex IS NOT NULL
    GROUP BY PonIndex;

    BEGIN TRAN;
    INSERT dbo.SnmpPonPorts (OltId, PonIndex, Name, FirstSeenAtUtc, LastSeenAtUtc)
    SELECT @OltId, r.PonIndex, r.Name, @PolledAtUtc, @PolledAtUtc
    FROM @Rows r
    WHERE NOT EXISTS (SELECT 1 FROM dbo.SnmpPonPorts p WITH (UPDLOCK, HOLDLOCK) WHERE p.OltId = @OltId AND p.PonIndex = r.PonIndex);

    UPDATE r SET PonPortId = p.PonPortId FROM @Rows r JOIN dbo.SnmpPonPorts p ON p.OltId = @OltId AND p.PonIndex = r.PonIndex;

    UPDATE p SET Name = COALESCE(r.Name, p.Name),
        LastSeenAtUtc = CASE WHEN @PolledAtUtc > p.LastSeenAtUtc THEN @PolledAtUtc ELSE p.LastSeenAtUtc END
    FROM dbo.SnmpPonPorts p JOIN @Rows r ON r.PonPortId = p.PonPortId;

    UPDATE c SET PolledAtUtc = @PolledAtUtc, IsStale = 0, AdminStatus = r.AdminStatus, OperStatus = r.OperStatus,
        RegisteredOnus = r.RegisteredOnus, OnlineOnus = r.OnlineOnus, OfflineOnus = r.OfflineOnus,
        TxPowerDbm = r.TxPowerDbm, TxPowerRaw = r.TxPowerRaw, InOctets = r.InOctets, OutOctets = r.OutOctets,
        InBps = CASE WHEN r.InOctets >= c.InOctets
                     THEN CAST((r.InOctets - c.InOctets) * 8 / NULLIF(DATEDIFF(SECOND, c.PolledAtUtc, @PolledAtUtc), 0) AS decimal(20,0)) END,
        OutBps = CASE WHEN r.OutOctets >= c.OutOctets
                      THEN CAST((r.OutOctets - c.OutOctets) * 8 / NULLIF(DATEDIFF(SECOND, c.PolledAtUtc, @PolledAtUtc), 0) AS decimal(20,0)) END,
        UpdatedAtUtc = SYSUTCDATETIME()
    FROM dbo.SnmpPonCurrentStatus c JOIN @Rows r ON r.PonPortId = c.PonPortId
    WHERE c.PolledAtUtc < @PolledAtUtc;

    INSERT dbo.SnmpPonCurrentStatus (PonPortId, PolledAtUtc, AdminStatus, OperStatus, RegisteredOnus, OnlineOnus, OfflineOnus,
        TxPowerDbm, TxPowerRaw, InOctets, OutOctets)
    SELECT r.PonPortId, @PolledAtUtc, r.AdminStatus, r.OperStatus, r.RegisteredOnus, r.OnlineOnus, r.OfflineOnus,
        r.TxPowerDbm, r.TxPowerRaw, r.InOctets, r.OutOctets
    FROM @Rows r
    WHERE NOT EXISTS (SELECT 1 FROM dbo.SnmpPonCurrentStatus c WHERE c.PonPortId = r.PonPortId);

    INSERT dbo.SnmpPonHistory (PonPortId, PolledAtUtc, OperStatus, RegisteredOnus, OnlineOnus, OfflineOnus, TxPowerDbm, InOctets, OutOctets, InBps, OutBps)
    SELECT r.PonPortId, @PolledAtUtc, r.OperStatus, r.RegisteredOnus, r.OnlineOnus, r.OfflineOnus, r.TxPowerDbm, r.InOctets, r.OutOctets,
        CASE WHEN c.PolledAtUtc = @PolledAtUtc THEN c.InBps END, CASE WHEN c.PolledAtUtc = @PolledAtUtc THEN c.OutBps END
    FROM @Rows r LEFT JOIN dbo.SnmpPonCurrentStatus c ON c.PonPortId = r.PonPortId
    WHERE NOT EXISTS (SELECT 1 FROM dbo.SnmpPonHistory h WHERE h.PonPortId = r.PonPortId AND h.PolledAtUtc = @PolledAtUtc);

    UPDATE c SET IsStale = 1, UpdatedAtUtc = SYSUTCDATETIME()
    FROM dbo.SnmpPonCurrentStatus c JOIN dbo.SnmpPonPorts p ON p.PonPortId = c.PonPortId
    WHERE p.OltId = @OltId AND c.IsStale = 0 AND NOT EXISTS (SELECT 1 FROM @Rows r WHERE r.PonPortId = c.PonPortId);
    COMMIT;
END;
GO

-- @Onus: JSON array of ONU rows. Keys: PonIndex, OnuIndex, SerialNumber (normalised), inventory fields, status fields,
-- "<Property>Raw" raw values, and Alerts: [{ Type, Severity, Message }] with the alerts active for that ONU now.
-- ONUs missing from the poll are marked stale (never offline). Their alerts are left unchanged.
CREATE OR ALTER PROCEDURE dbo.usp_SnmpSaveOnuPoll
    @OltId int,
    @PolledAtUtc datetime2(0),
    @Onus nvarchar(max)
AS
BEGIN
    SET NOCOUNT ON; SET XACT_ABORT ON;
    DECLARE @Rows TABLE (
        RowNo int IDENTITY(1,1) PRIMARY KEY, OnuId int NULL,
        PonIndex int NOT NULL, OnuIndex int NOT NULL, SerialNumber varchar(32) NULL,
        Name nvarchar(200), Description nvarchar(400), Vendor nvarchar(100), Model nvarchar(100), MacAddress varchar(17),
        HardwareVersion nvarchar(100), FirmwareVersion nvarchar(100),
        Status varchar(32), StatusRaw nvarchar(64), LastDisconnectReason nvarchar(200),
        RxPowerDbm decimal(6,2), RxPowerRaw nvarchar(64), TxPowerDbm decimal(6,2), TxPowerRaw nvarchar(64),
        OltRxPowerDbm decimal(6,2), OltRxPowerRaw nvarchar(64), DistanceM int, TemperatureC decimal(6,2),
        VoltageV decimal(7,3), BiasCurrentMa decimal(9,3), InOctets decimal(20,0), OutOctets decimal(20,0),
        Alerts nvarchar(max));
    DECLARE @New TABLE (RowNo int PRIMARY KEY, OnuId int NOT NULL);
    DECLARE @Alerts TABLE (OnuId int NOT NULL, AlertType varchar(50) NOT NULL, Severity varchar(20) NOT NULL,
        Message nvarchar(400) NOT NULL, PRIMARY KEY (OnuId, AlertType));

    INSERT @Rows (PonIndex, OnuIndex, SerialNumber, Name, Description, Vendor, Model, MacAddress, HardwareVersion, FirmwareVersion,
        Status, StatusRaw, LastDisconnectReason, RxPowerDbm, RxPowerRaw, TxPowerDbm, TxPowerRaw, OltRxPowerDbm, OltRxPowerRaw,
        DistanceM, TemperatureC, VoltageV, BiasCurrentMa, InOctets, OutOctets, Alerts)
    SELECT j.PonIndex, j.OnuIndex, j.SerialNumber, j.Name, j.Description, j.Vendor, j.Model, j.MacAddress, j.HardwareVersion, j.FirmwareVersion,
        j.Status, j.StatusRaw, j.LastDisconnectReason, j.RxPowerDbm, j.RxPowerRaw, j.TxPowerDbm, j.TxPowerRaw, j.OltRxPowerDbm, j.OltRxPowerRaw,
        j.DistanceM, j.TemperatureC, j.VoltageV, j.BiasCurrentMa, j.InOctets, j.OutOctets, j.Alerts
    FROM OPENJSON(@Onus) WITH (
        PonIndex int '$.PonIndex', OnuIndex int '$.OnuIndex', SerialNumber varchar(32) '$.SerialNumber',
        Name nvarchar(200) '$.Name', Description nvarchar(400) '$.Description', Vendor nvarchar(100) '$.Vendor',
        Model nvarchar(100) '$.Model', MacAddress varchar(17) '$.MacAddress',
        HardwareVersion nvarchar(100) '$.HardwareVersion', FirmwareVersion nvarchar(100) '$.FirmwareVersion',
        Status varchar(32) '$.Status', StatusRaw nvarchar(64) '$.StatusRaw', LastDisconnectReason nvarchar(200) '$.LastDisconnectReason',
        RxPowerDbm decimal(6,2) '$.RxPowerDbm', RxPowerRaw nvarchar(64) '$.RxPowerDbmRaw',
        TxPowerDbm decimal(6,2) '$.TxPowerDbm', TxPowerRaw nvarchar(64) '$.TxPowerDbmRaw',
        OltRxPowerDbm decimal(6,2) '$.OltRxPowerDbm', OltRxPowerRaw nvarchar(64) '$.OltRxPowerDbmRaw',
        DistanceM int '$.DistanceM', TemperatureC decimal(6,2) '$.TemperatureC', VoltageV decimal(7,3) '$.VoltageV',
        BiasCurrentMa decimal(9,3) '$.BiasCurrentMa', InOctets decimal(20,0) '$.InOctets', OutOctets decimal(20,0) '$.OutOctets',
        Alerts nvarchar(max) '$.Alerts' AS JSON) j
    WHERE j.PonIndex IS NOT NULL AND j.OnuIndex IS NOT NULL;

    -- One row per serial and per slot.
    DELETE r FROM @Rows r WHERE r.SerialNumber IS NOT NULL
        AND EXISTS (SELECT 1 FROM @Rows d WHERE d.SerialNumber = r.SerialNumber AND d.RowNo < r.RowNo);
    DELETE r FROM @Rows r
        WHERE EXISTS (SELECT 1 FROM @Rows d WHERE d.PonIndex = r.PonIndex AND d.OnuIndex = r.OnuIndex AND d.RowNo < r.RowNo);

    BEGIN TRAN;
    -- 1. Match by serial. 2. Rows without serial match a slot recorded without serial.
    -- 3. A serial seen for the first time adopts a serial-less record in the same slot.
    UPDATE r SET OnuId = i.OnuId
    FROM @Rows r JOIN dbo.SnmpOnuInventory i WITH (UPDLOCK, HOLDLOCK) ON i.OltId = @OltId AND i.SerialNumber = r.SerialNumber
    WHERE r.SerialNumber IS NOT NULL;

    UPDATE r SET OnuId = i.OnuId
    FROM @Rows r JOIN dbo.SnmpOnuInventory i WITH (UPDLOCK, HOLDLOCK)
        ON i.OltId = @OltId AND i.SerialNumber IS NULL AND i.PonIndex = r.PonIndex AND i.OnuIndex = r.OnuIndex
    WHERE r.OnuId IS NULL;

    MERGE dbo.SnmpOnuInventory AS t
    USING (SELECT * FROM @Rows WHERE OnuId IS NULL) AS s ON 1 = 0
    WHEN NOT MATCHED THEN
        INSERT (OltId, SerialNumber, PonIndex, OnuIndex, Name, Description, Vendor, Model, MacAddress, HardwareVersion, FirmwareVersion,
            FirstSeenAtUtc, LastSeenAtUtc)
        VALUES (@OltId, s.SerialNumber, s.PonIndex, s.OnuIndex, s.Name, s.Description, s.Vendor, s.Model, s.MacAddress,
            s.HardwareVersion, s.FirmwareVersion, @PolledAtUtc, @PolledAtUtc)
    OUTPUT s.RowNo, inserted.OnuId INTO @New (RowNo, OnuId);

    UPDATE r SET OnuId = n.OnuId FROM @Rows r JOIN @New n ON n.RowNo = r.RowNo;

    UPDATE i SET SerialNumber = COALESCE(r.SerialNumber, i.SerialNumber), PonIndex = r.PonIndex, OnuIndex = r.OnuIndex,
        Name = COALESCE(r.Name, i.Name), Description = COALESCE(r.Description, i.Description), Vendor = COALESCE(r.Vendor, i.Vendor),
        Model = COALESCE(r.Model, i.Model), MacAddress = COALESCE(r.MacAddress, i.MacAddress),
        HardwareVersion = COALESCE(r.HardwareVersion, i.HardwareVersion), FirmwareVersion = COALESCE(r.FirmwareVersion, i.FirmwareVersion),
        LastSeenAtUtc = CASE WHEN @PolledAtUtc > i.LastSeenAtUtc THEN @PolledAtUtc ELSE i.LastSeenAtUtc END
    FROM dbo.SnmpOnuInventory i JOIN @Rows r ON r.OnuId = i.OnuId
    WHERE NOT EXISTS (SELECT 1 FROM @New n WHERE n.OnuId = i.OnuId);

    UPDATE c SET PolledAtUtc = @PolledAtUtc, IsStale = 0, Status = r.Status, StatusRaw = r.StatusRaw,
        LastDisconnectReason = r.LastDisconnectReason, RxPowerDbm = r.RxPowerDbm, RxPowerRaw = r.RxPowerRaw,
        TxPowerDbm = r.TxPowerDbm, TxPowerRaw = r.TxPowerRaw, OltRxPowerDbm = r.OltRxPowerDbm, OltRxPowerRaw = r.OltRxPowerRaw,
        DistanceM = r.DistanceM, TemperatureC = r.TemperatureC, VoltageV = r.VoltageV, BiasCurrentMa = r.BiasCurrentMa,
        InOctets = r.InOctets, OutOctets = r.OutOctets,
        InBps = CASE WHEN r.InOctets >= c.InOctets
                     THEN CAST((r.InOctets - c.InOctets) * 8 / NULLIF(DATEDIFF(SECOND, c.PolledAtUtc, @PolledAtUtc), 0) AS decimal(20,0)) END,
        OutBps = CASE WHEN r.OutOctets >= c.OutOctets
                      THEN CAST((r.OutOctets - c.OutOctets) * 8 / NULLIF(DATEDIFF(SECOND, c.PolledAtUtc, @PolledAtUtc), 0) AS decimal(20,0)) END,
        UpdatedAtUtc = SYSUTCDATETIME()
    FROM dbo.SnmpOnuCurrentStatus c JOIN @Rows r ON r.OnuId = c.OnuId
    WHERE c.PolledAtUtc < @PolledAtUtc;

    INSERT dbo.SnmpOnuCurrentStatus (OnuId, PolledAtUtc, Status, StatusRaw, LastDisconnectReason, RxPowerDbm, RxPowerRaw,
        TxPowerDbm, TxPowerRaw, OltRxPowerDbm, OltRxPowerRaw, DistanceM, TemperatureC, VoltageV, BiasCurrentMa, InOctets, OutOctets)
    SELECT r.OnuId, @PolledAtUtc, r.Status, r.StatusRaw, r.LastDisconnectReason, r.RxPowerDbm, r.RxPowerRaw,
        r.TxPowerDbm, r.TxPowerRaw, r.OltRxPowerDbm, r.OltRxPowerRaw, r.DistanceM, r.TemperatureC, r.VoltageV, r.BiasCurrentMa,
        r.InOctets, r.OutOctets
    FROM @Rows r
    WHERE NOT EXISTS (SELECT 1 FROM dbo.SnmpOnuCurrentStatus c WHERE c.OnuId = r.OnuId);

    INSERT dbo.SnmpOnuHistory (OnuId, PolledAtUtc, Status, RxPowerDbm, TxPowerDbm, OltRxPowerDbm, DistanceM, TemperatureC, VoltageV,
        BiasCurrentMa, InOctets, OutOctets, InBps, OutBps)
    SELECT r.OnuId, @PolledAtUtc, r.Status, r.RxPowerDbm, r.TxPowerDbm, r.OltRxPowerDbm, r.DistanceM, r.TemperatureC, r.VoltageV,
        r.BiasCurrentMa, r.InOctets, r.OutOctets,
        CASE WHEN c.PolledAtUtc = @PolledAtUtc THEN c.InBps END, CASE WHEN c.PolledAtUtc = @PolledAtUtc THEN c.OutBps END
    FROM @Rows r LEFT JOIN dbo.SnmpOnuCurrentStatus c ON c.OnuId = r.OnuId
    WHERE NOT EXISTS (SELECT 1 FROM dbo.SnmpOnuHistory h WHERE h.OnuId = r.OnuId AND h.PolledAtUtc = @PolledAtUtc);

    UPDATE c SET IsStale = 1, UpdatedAtUtc = SYSUTCDATETIME()
    FROM dbo.SnmpOnuCurrentStatus c JOIN dbo.SnmpOnuInventory i ON i.OnuId = c.OnuId
    WHERE i.OltId = @OltId AND c.IsStale = 0 AND NOT EXISTS (SELECT 1 FROM @Rows r WHERE r.OnuId = c.OnuId);

    -- Alerts: raise new, clear ones whose condition no longer holds, for ONUs in this poll only.
    INSERT @Alerts (OnuId, AlertType, Severity, Message)
    SELECT r.OnuId, a.AlertType, MAX(a.Severity), MAX(a.Message)
    FROM @Rows r
    CROSS APPLY OPENJSON(r.Alerts) WITH (AlertType varchar(50) '$.Type', Severity varchar(20) '$.Severity', Message nvarchar(400) '$.Message') a
    WHERE a.AlertType IS NOT NULL AND a.Severity IS NOT NULL AND a.Message IS NOT NULL
    GROUP BY r.OnuId, a.AlertType;

    -- Every raise and clear is also queued for e-mail (dbo.SnmpNotifications). Both statements only touch rows that
    -- change state, so a retry of the same poll queues nothing new.
    DECLARE @Changes TABLE (OnuId int NOT NULL, OnuAlertId bigint NOT NULL, EventType varchar(10) NOT NULL,
        AlertType varchar(50) NOT NULL, Severity varchar(20) NOT NULL, Message nvarchar(400) NOT NULL);

    UPDATE al SET ClearedAtUtc = @PolledAtUtc
    OUTPUT inserted.OnuId, inserted.OnuAlertId, 'Cleared', inserted.AlertType, inserted.Severity, inserted.Message INTO @Changes
    FROM dbo.SnmpOnuAlerts al JOIN @Rows r ON r.OnuId = al.OnuId
    WHERE al.ClearedAtUtc IS NULL AND al.RaisedAtUtc <= @PolledAtUtc
      AND NOT EXISTS (SELECT 1 FROM @Alerts x WHERE x.OnuId = al.OnuId AND x.AlertType = al.AlertType);

    INSERT dbo.SnmpOnuAlerts (OnuId, AlertType, Severity, Message, RaisedAtUtc)
    OUTPUT inserted.OnuId, inserted.OnuAlertId, 'Raised', inserted.AlertType, inserted.Severity, inserted.Message INTO @Changes
    SELECT x.OnuId, x.AlertType, x.Severity, x.Message, @PolledAtUtc
    FROM @Alerts x
    WHERE NOT EXISTS (SELECT 1 FROM dbo.SnmpOnuAlerts al WHERE al.OnuId = x.OnuId AND al.AlertType = x.AlertType AND al.ClearedAtUtc IS NULL);

    INSERT dbo.SnmpNotifications (OltId, EventType, AlertType, OnuId, OnuAlertId, Severity, Message, OccurredAtUtc)
    SELECT @OltId, c.EventType, c.AlertType, c.OnuId, c.OnuAlertId, c.Severity, c.Message, @PolledAtUtc
    FROM @Changes c;
    COMMIT;
END;
GO

-- Used when a PON or ONU table walk fails: keep last readings, flag them stale.
CREATE OR ALTER PROCEDURE dbo.usp_SnmpMarkStale
    @OltId int,
    @Scope varchar(10)
AS
BEGIN
    SET NOCOUNT ON;
    IF @Scope = 'Pon'
        UPDATE c SET IsStale = 1, UpdatedAtUtc = SYSUTCDATETIME()
        FROM dbo.SnmpPonCurrentStatus c JOIN dbo.SnmpPonPorts p ON p.PonPortId = c.PonPortId
        WHERE p.OltId = @OltId AND c.IsStale = 0;
    ELSE IF @Scope = 'Onu'
        UPDATE c SET IsStale = 1, UpdatedAtUtc = SYSUTCDATETIME()
        FROM dbo.SnmpOnuCurrentStatus c JOIN dbo.SnmpOnuInventory i ON i.OnuId = c.OnuId
        WHERE i.OltId = @OltId AND c.IsStale = 0;
    ELSE
        THROW 50001, 'Scope must be Pon or Onu.', 1;
END;
GO

CREATE OR ALTER PROCEDURE dbo.usp_SnmpLogPoll
    @OltId int,
    @StartedAtUtc datetime2(3),
    @CompletedAtUtc datetime2(3),
    @Outcome varchar(20),
    @PonCount int,
    @OnuCount int,
    @RequestCount int,
    @Message nvarchar(1000)
AS
BEGIN
    SET NOCOUNT ON;
    IF NOT EXISTS (SELECT 1 FROM dbo.SnmpPollingLogs WHERE OltId = @OltId AND StartedAtUtc = @StartedAtUtc)
        INSERT dbo.SnmpPollingLogs (OltId, StartedAtUtc, CompletedAtUtc, Outcome, PonCount, OnuCount, RequestCount, Message)
        VALUES (@OltId, @StartedAtUtc, @CompletedAtUtc, @Outcome, @PonCount, @OnuCount, @RequestCount, @Message);
END;
GO

-- Deletes one batch (up to @BatchSize rows per table) older than @RetentionDays from history tables, polling logs
-- cleared alerts and notifications. Inventory and current-status tables are never touched. Call repeatedly until @Deleted = 0.
CREATE OR ALTER PROCEDURE dbo.usp_SnmpCleanupHistory
    @RetentionDays int,
    @BatchSize int,
    @Deleted int OUTPUT
AS
BEGIN
    SET NOCOUNT ON;
    IF @RetentionDays IS NULL OR @RetentionDays < 1 THROW 50002, 'RetentionDays must be at least 1.', 1;
    IF @BatchSize IS NULL OR @BatchSize < 1 OR @BatchSize > 100000 THROW 50003, 'BatchSize must be 1-100000.', 1;

    DECLARE @Cutoff datetime2(0) = DATEADD(DAY, -@RetentionDays, SYSUTCDATETIME());
    SET @Deleted = 0;
    DELETE TOP (@BatchSize) FROM dbo.SnmpOnuHistory WHERE PolledAtUtc < @Cutoff;   SET @Deleted += @@ROWCOUNT;
    DELETE TOP (@BatchSize) FROM dbo.SnmpPonHistory WHERE PolledAtUtc < @Cutoff;   SET @Deleted += @@ROWCOUNT;
    DELETE TOP (@BatchSize) FROM dbo.SnmpOltHistory WHERE PolledAtUtc < @Cutoff;   SET @Deleted += @@ROWCOUNT;
    DELETE TOP (@BatchSize) FROM dbo.SnmpPollingLogs WHERE StartedAtUtc < @Cutoff; SET @Deleted += @@ROWCOUNT;
    DELETE TOP (@BatchSize) FROM dbo.SnmpOnuAlerts WHERE ClearedAtUtc < @Cutoff;   SET @Deleted += @@ROWCOUNT;
    DELETE TOP (@BatchSize) FROM dbo.SnmpNotifications WHERE OccurredAtUtc < @Cutoff; SET @Deleted += @@ROWCOUNT;
END;
GO
