<#
.SYNOPSIS
    Installs one VSOL SNMP collector instance as a Windows Service. Run in an elevated PowerShell.

.DESCRIPTION
    - Registers the service (automatic start, restart on failure).
    - Stores the SNMP community and SQL connection string as service-only environment variables
      (HKLM\SYSTEM\CurrentControlSet\Services\<name>\Environment). Values are read from secure prompts,
      never from the command line, and are not printed.
    - Restricts that registry key to SYSTEM, Administrators and the service account.
    Does not start the service unless -Start is given.

.EXAMPLE
    .\Install-CollectorService.ps1 -InstanceName olt-192-168-111-201 -ExePath C:\Services\VSOL-SNMP\olt-192-168-111-201\VSOL.SNMP.Worker.exe -ServiceAccount 'NT SERVICE\VSOL-SNMP-olt-192-168-111-201'
#>
[CmdletBinding(SupportsShouldProcess)]
param(
    [Parameter(Mandatory)] [ValidatePattern('^[A-Za-z0-9._-]{1,60}$')] [string]$InstanceName,
    [Parameter(Mandatory)] [string]$ExePath,
    # Default: virtual account NT SERVICE\<service name> (no password). For a domain account or gMSA pass it here.
    [string]$ServiceAccount,
    [pscredential]$ServiceCredential,
    [switch]$Start
)
$ErrorActionPreference = 'Stop'

$principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { throw 'Run this script in an elevated PowerShell.' }
if (-not (Test-Path $ExePath)) { throw "Executable not found: $ExePath" }

$name = "VSOL-SNMP-$InstanceName"
if (Get-Service -Name $name -ErrorAction SilentlyContinue) { throw "Service $name already exists. Use Uninstall-CollectorService.ps1 first." }
if (-not $ServiceAccount) { $ServiceAccount = "NT SERVICE\$name" }

function Read-Secret([string]$prompt) {
    $secure = Read-Host -Prompt $prompt -AsSecureString
    $bstr = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($secure)
    try { [Runtime.InteropServices.Marshal]::PtrToStringBSTR($bstr) } finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr) }
}
$community = Read-Secret 'Read-only SNMP community'
$connection = Read-Secret 'SQL connection string for the collector login'
if (-not $community -or -not $connection) { throw 'Community and connection string are required.' }

if ($PSCmdlet.ShouldProcess($name, 'Create service')) {
    $params = @{ Name = $name; BinaryPathName = "`"$ExePath`""; DisplayName = "VSOL SNMP Collector ($InstanceName)"; StartupType = 'Automatic'
                 Description = 'Polls one VSOL OLT over SNMP v2c (read-only) and stores results in SQL Server.' }
    if ($ServiceCredential) { $params.Credential = $ServiceCredential }
    New-Service @params | Out-Null

    if (-not $ServiceCredential) { & sc.exe config $name obj= "$ServiceAccount" | Out-Null }
    & sc.exe failure $name reset= 86400 actions= restart/60000/restart/60000/restart/60000 | Out-Null

    $key = "HKLM:\SYSTEM\CurrentControlSet\Services\$name"
    New-ItemProperty -Path $key -Name Environment -PropertyType MultiString -Force -Value @(
        "VSOL_Snmp__Community=$community",
        "VSOL_ConnectionStrings__SnmpDb=$connection") | Out-Null

    # Only SYSTEM, Administrators and the service account may read the service key (it holds the secrets).
    $acl = New-Object Security.AccessControl.RegistrySecurity
    $acl.SetAccessRuleProtection($true, $false)
    foreach ($id in 'NT AUTHORITY\SYSTEM', 'BUILTIN\Administrators') {
        $acl.AddAccessRule((New-Object Security.AccessControl.RegistryAccessRule($id, 'FullControl', 'ContainerInherit,ObjectInherit', 'None', 'Allow')))
    }
    $acl.AddAccessRule((New-Object Security.AccessControl.RegistryAccessRule($ServiceAccount, 'ReadKey', 'ContainerInherit,ObjectInherit', 'None', 'Allow')))
    Set-Acl -Path $key -AclObject $acl

    # The service account needs to write its log folder.
    $logs = Join-Path (Split-Path -Parent $ExePath) 'logs'
    New-Item -ItemType Directory -Force -Path $logs | Out-Null
    $folderAcl = Get-Acl $logs
    $folderAcl.AddAccessRule((New-Object Security.AccessControl.FileSystemAccessRule($ServiceAccount, 'Modify', 'ContainerInherit,ObjectInherit', 'None', 'Allow')))
    Set-Acl -Path $logs -AclObject $folderAcl

    Remove-Variable community, connection
    Write-Host "Installed $name (account: $ServiceAccount)."
    if ($Start) { Start-Service $name; Write-Host "Started $name. Check $logs for 'Poll of ... finished'." }
    else { Write-Host "Start it with: Start-Service $name" }
}
