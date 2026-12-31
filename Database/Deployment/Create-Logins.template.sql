-- TEMPLATE: run manually as a server administrator after Deploy-Database.ps1. Not run by the deployment script.
-- Replace the <...> placeholders. Use strong, unique passwords stored in a vault, or Windows logins instead.

USE master;
-- SQL logins (skip if using Windows/gMSA logins: CREATE LOGIN [DOMAIN\svc-vsol-snmp$] FROM WINDOWS;)
IF SUSER_ID(N'svc_vsol_snmp_collector') IS NULL
    CREATE LOGIN svc_vsol_snmp_collector WITH PASSWORD = N'<strong password>', CHECK_POLICY = ON;
IF SUSER_ID(N'svc_vsol_snmp_web') IS NULL
    CREATE LOGIN svc_vsol_snmp_web WITH PASSWORD = N'<strong password>', CHECK_POLICY = ON;
GO

USE SNMPDB;
IF DATABASE_PRINCIPAL_ID(N'svc_vsol_snmp_collector') IS NULL CREATE USER svc_vsol_snmp_collector FOR LOGIN svc_vsol_snmp_collector;
IF DATABASE_PRINCIPAL_ID(N'svc_vsol_snmp_web') IS NULL CREATE USER svc_vsol_snmp_web FOR LOGIN svc_vsol_snmp_web;
ALTER ROLE SnmpCollector ADD MEMBER svc_vsol_snmp_collector;
ALTER ROLE SnmpWebReader ADD MEMBER svc_vsol_snmp_web;
GO
