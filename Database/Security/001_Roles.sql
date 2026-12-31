-- Least-privilege database roles. Members get no direct table access: procedures and views are owned by dbo,
-- so ownership chaining lets them read and write only through these objects.
--   SnmpCollector  : VSOL.SNMP.Worker (EXECUTE on collector procedures only)
--   SnmpWebReader  : existing web application (SELECT on views, EXECUTE on read procedures and customer mapping)
-- Logins and users are created separately (Deployment\Create-Logins.template.sql).

IF DATABASE_PRINCIPAL_ID(N'SnmpCollector') IS NULL CREATE ROLE SnmpCollector;
GO
GRANT EXECUTE ON dbo.usp_SnmpEnsureOlt        TO SnmpCollector;
GRANT EXECUTE ON dbo.usp_SnmpSyncOidMappings  TO SnmpCollector;
GRANT EXECUTE ON dbo.usp_SnmpSaveOltPoll      TO SnmpCollector;
GRANT EXECUTE ON dbo.usp_SnmpSavePonPoll      TO SnmpCollector;
GRANT EXECUTE ON dbo.usp_SnmpSaveOnuPoll      TO SnmpCollector;
GRANT EXECUTE ON dbo.usp_SnmpMarkStale        TO SnmpCollector;
GRANT EXECUTE ON dbo.usp_SnmpLogPoll          TO SnmpCollector;
GRANT EXECUTE ON dbo.usp_SnmpCleanupHistory   TO SnmpCollector;
GRANT EXECUTE ON dbo.usp_SnmpGetPendingNotifications TO SnmpCollector;
GRANT EXECUTE ON dbo.usp_SnmpUpdateNotifications     TO SnmpCollector;
GO

IF DATABASE_PRINCIPAL_ID(N'SnmpWebReader') IS NULL CREATE ROLE SnmpWebReader;
GO
GRANT SELECT  ON dbo.vw_SnmpOltStatus          TO SnmpWebReader;
GRANT SELECT  ON dbo.vw_SnmpPonStatus          TO SnmpWebReader;
GRANT SELECT  ON dbo.vw_SnmpOnuStatus          TO SnmpWebReader;
GRANT SELECT  ON dbo.vw_SnmpOnuActiveAlerts    TO SnmpWebReader;
GRANT EXECUTE ON dbo.usp_SnmpGetOltStatus      TO SnmpWebReader;
GRANT EXECUTE ON dbo.usp_SnmpGetOnuStatus      TO SnmpWebReader;
GRANT EXECUTE ON dbo.usp_SnmpGetOnuHistory     TO SnmpWebReader;
GRANT EXECUTE ON dbo.usp_SnmpGetActiveAlerts   TO SnmpWebReader;
GRANT EXECUTE ON dbo.usp_SnmpSetCustomerMapping TO SnmpWebReader; -- remove if the web app must not edit mappings
GO
