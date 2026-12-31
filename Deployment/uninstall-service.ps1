<#
.SYNOPSIS
    Stops and removes the VSOL SNMP Collector Windows Service. Run elevated, usually through uninstall-service.cmd.

.DESCRIPTION
    Only the service is removed. The folder, appsettings.Production.json, logs and the database data stay, so the
    service can be installed again with install-service.cmd (it reuses the existing settings file).

.PARAMETER ServiceName
    Service to remove. Default VSOL-SNMP-Collector.

.EXAMPLE
    uninstall-service.cmd -ServiceName VSOL-OLT1
#>
[CmdletBinding()]
param([ValidatePattern('^[A-Za-z0-9._-]{1,80}$')] [string]$ServiceName = 'VSOL-SNMP-Collector')

$ErrorActionPreference = 'Stop'
try {
    $principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
    if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
        throw 'Run this in an elevated prompt (right-click > Run as Administrator).'
    }
    $service = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
    if (-not $service) { Write-Host "Service $ServiceName not found; nothing to remove."; exit 0 }

    if ($service.Status -ne 'Stopped') {
        Write-Host "Stopping $ServiceName ..."
        Stop-Service -Name $ServiceName -Force
        $service.WaitForStatus('Stopped', [TimeSpan]::FromSeconds(60))
    }
    $out = & sc.exe delete $ServiceName 2>&1
    if ($LASTEXITCODE -ne 0) { throw "sc.exe delete failed: $out" }
    Write-Host "Removed service $ServiceName. Files, settings, logs and database data were kept."
}
catch { Write-Host "ERROR: $($_.Exception.Message)" -ForegroundColor Red; exit 1 }
