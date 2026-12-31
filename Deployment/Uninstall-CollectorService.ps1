<#
.SYNOPSIS
    Stops and removes one VSOL SNMP collector Windows Service (and its stored secrets). Run elevated.
    Database data, published files and logs are not touched.
#>
[CmdletBinding(SupportsShouldProcess, ConfirmImpact = 'High')]
param([Parameter(Mandatory)] [ValidatePattern('^[A-Za-z0-9._-]{1,60}$')] [string]$InstanceName)
$ErrorActionPreference = 'Stop'
$name = "VSOL-SNMP-$InstanceName"
$service = Get-Service -Name $name -ErrorAction SilentlyContinue
if (-not $service) { Write-Host "Service $name not found."; return }
if ($PSCmdlet.ShouldProcess($name, 'Stop and delete service')) {
    if ($service.Status -ne 'Stopped') { Stop-Service $name -Force }
    & sc.exe delete $name | Out-Null
    Write-Host "Removed $name. Its environment (secrets) was removed with the service key."
}
