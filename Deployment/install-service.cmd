@echo off
rem Installs the VSOL SNMP Collector in this folder as a Windows Service. Run as Administrator.
rem Example: install-service.cmd -ServiceName VSOL-OLT1 -Start
rem Help:    powershell -NoProfile -Command "Get-Help '%~dp0install-service.ps1' -Detailed"
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0install-service.ps1" %*
exit /b %ERRORLEVEL%
