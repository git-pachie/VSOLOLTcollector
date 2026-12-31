-- Notification outbox. The save procedures add a row when an ONU alert is raised or cleared and when the OLT
-- becomes unreachable or reachable again. VSOL.SNMP.Worker sends Pending rows by email and updates Status.
--   Status: Pending (not sent yet, or waiting to retry), Sent, Skipped (alert type not selected for e-mail),
--           Expired (older than Notifications:MaxAgeHours when it could be sent).
IF OBJECT_ID(N'dbo.SnmpNotifications', N'U') IS NULL
CREATE TABLE dbo.SnmpNotifications
(
    NotificationId    bigint IDENTITY(1,1) NOT NULL CONSTRAINT PK_SnmpNotifications PRIMARY KEY,
    OltId             int           NOT NULL CONSTRAINT FK_SnmpNotifications_Olt REFERENCES dbo.SnmpOltDevices (OltId),
    EventType         varchar(10)   NOT NULL CONSTRAINT CK_SnmpNotifications_EventType CHECK (EventType IN ('Raised','Cleared')),
    AlertType         varchar(50)   NOT NULL,
    OnuId             int           NULL CONSTRAINT FK_SnmpNotifications_Onu REFERENCES dbo.SnmpOnuInventory (OnuId),
    OnuAlertId        bigint        NULL,   -- no FK: retention deletes cleared alerts independently
    Severity          varchar(20)   NOT NULL,
    Message           nvarchar(400) NOT NULL,
    OccurredAtUtc     datetime2(0)  NOT NULL,
    CreatedAtUtc      datetime2(0)  NOT NULL CONSTRAINT DF_SnmpNotifications_Created DEFAULT SYSUTCDATETIME(),
    Status            varchar(10)   NOT NULL CONSTRAINT DF_SnmpNotifications_Status DEFAULT 'Pending'
                                    CONSTRAINT CK_SnmpNotifications_Status CHECK (Status IN ('Pending','Sent','Skipped','Expired')),
    Attempts          int           NOT NULL CONSTRAINT DF_SnmpNotifications_Attempts DEFAULT 0,
    LastAttemptAtUtc  datetime2(0)  NULL,
    SentAtUtc         datetime2(0)  NULL,
    LastError         nvarchar(400) NULL
);
GO
