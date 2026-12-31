-- Notification outbox procedures called by VSOL.SNMP.Worker (NotificationWorker).

-- Pending notifications for one OLT, oldest first, with the ONU's identity and current reading.
-- Rows that failed to send are returned again only when their last attempt is at or before @RetryBeforeUtc.
CREATE OR ALTER PROCEDURE dbo.usp_SnmpGetPendingNotifications
    @OltId int,
    @RetryBeforeUtc datetime2(0),
    @MaxRows int
AS
BEGIN
    SET NOCOUNT ON;
    IF @MaxRows IS NULL OR @MaxRows < 1 OR @MaxRows > 1000 THROW 50004, 'MaxRows must be 1-1000.', 1;

    SELECT TOP (@MaxRows)
        n.NotificationId, n.EventType, n.AlertType, n.Severity, n.Message, n.OccurredAtUtc, n.Attempts,
        i.PonIndex, i.OnuIndex, i.SerialNumber, i.Name AS OnuName,
        c.Status AS OnuStatus, c.RxPowerDbm, c.TxPowerDbm
    FROM dbo.SnmpNotifications n
    LEFT JOIN dbo.SnmpOnuInventory i ON i.OnuId = n.OnuId
    LEFT JOIN dbo.SnmpOnuCurrentStatus c ON c.OnuId = n.OnuId
    WHERE n.OltId = @OltId AND n.Status = 'Pending'
      AND (n.LastAttemptAtUtc IS NULL OR n.LastAttemptAtUtc <= @RetryBeforeUtc)
    ORDER BY n.OccurredAtUtc, n.NotificationId;
END;
GO

-- Records the result for a set of notifications (@Ids: JSON array of NotificationId). Only Pending rows of @OltId change.
--   Sent    : e-mail accepted by the SMTP server
--   Retry   : sending failed; stays Pending, Attempts + 1, LastError kept
--   Skipped : alert type not selected for e-mail
--   Expired : too old to be worth sending
CREATE OR ALTER PROCEDURE dbo.usp_SnmpUpdateNotifications
    @OltId int,
    @Ids nvarchar(max),
    @Outcome varchar(10),
    @AttemptAtUtc datetime2(0),
    @Error nvarchar(400)
AS
BEGIN
    SET NOCOUNT ON;
    IF @Outcome IS NULL OR @Outcome NOT IN ('Sent','Retry','Skipped','Expired') THROW 50005, 'Outcome must be Sent, Retry, Skipped or Expired.', 1;

    UPDATE n SET
        Status = CASE WHEN @Outcome = 'Retry' THEN 'Pending' ELSE @Outcome END,
        Attempts = n.Attempts + CASE WHEN @Outcome IN ('Sent','Retry') THEN 1 ELSE 0 END,
        LastAttemptAtUtc = CASE WHEN @Outcome IN ('Sent','Retry') THEN @AttemptAtUtc ELSE n.LastAttemptAtUtc END,
        SentAtUtc = CASE WHEN @Outcome = 'Sent' THEN @AttemptAtUtc ELSE n.SentAtUtc END,
        LastError = CASE WHEN @Outcome = 'Retry' THEN @Error ELSE n.LastError END
    FROM dbo.SnmpNotifications n
    JOIN OPENJSON(@Ids) WITH (Id bigint '$') j ON j.Id = n.NotificationId
    WHERE n.OltId = @OltId AND n.Status = 'Pending';
END;
GO
