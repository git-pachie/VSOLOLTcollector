@echo off
rem Stops and removes the VSOL SNMP Collector Windows Service (files and settings are kept). Run as Administrator.
rem Example: uninstall-service.cmd -ServiceName VSOL-OLT1
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0uninstall-service.ps1" %*
exit /b %ERRORLEVEL%
