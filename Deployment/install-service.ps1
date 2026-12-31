<#
.SYNOPSIS
    Installs the VSOL SNMP Collector in this folder as a Windows Service.

.DESCRIPTION
    Run from the publish folder in an elevated prompt (Run as Administrator), usually through install-service.cmd.
    The service runs from this folder, so copy the folder to its final place first (for example C:\Services\VSOL-OLT1).

    Steps:
      1. Creates appsettings.Production.json if it does not exist (or with -Reconfigure). Values not given as
         parameters are asked for; passwords and the SNMP community are typed hidden and never shown.
      2. Checks the settings, the database and the OLT (VSOL.SNMP.Worker.exe --validate).
      3. Creates the service with the chosen name, account and startup type, and restart on failure.
      4. Permissions: the service account can read this folder and write logs; appsettings.Production.json is
         readable only by Administrators, SYSTEM and the service account.
      5. Starts the service when -Start is given.

.PARAMETER ServiceName
    Windows service name. Default VSOL-SNMP-Collector. Use one name per OLT, for example VSOL-OLT1.
.PARAMETER DisplayName
    Name shown in services.msc. Default "VSOL SNMP Collector (<ServiceName>)".
.PARAMETER StartupType
    Automatic (default), AutomaticDelayed (starts about 2 minutes after boot), Manual or Disabled.
.PARAMETER Account
    Account the service runs as:
      Virtual (default)  NT SERVICE\<ServiceName>, no password, least privilege
      LocalService | NetworkService | LocalSystem
      DOMAIN\user        asks for the password (or pass -Credential); gets "Log on as a service"
      DOMAIN\gmsa$       group managed service account, no password
.PARAMETER InstanceName
    Polling:InstanceName for this OLT (log file name and OLT name in the database). Default from appsettings.json.
.PARAMETER OltIp
    OLT management IP. Default from appsettings.json.
.PARAMETER SqlServer
    SQL Server name or IP (asked for if missing).
.PARAMETER Database
    Database name. Default SNMPDB.
.PARAMETER SqlUser
    SQL login (asked for if missing; default svc_vsol_snmp_collector). The password is asked for, hidden.
.PARAMETER WindowsAuth
    Connect to SQL Server as the service account (Integrated Security) instead of a SQL login.
.PARAMETER NoTrustServerCertificate
    Require a trusted SQL Server certificate. By default TrustServerCertificate=True (self-signed certificates).
.PARAMETER Email
    Also set up e-mail alerts (asks for SMTP server, login, sender and recipients).
.PARAMETER Reconfigure
    Write a new appsettings.Production.json even if one exists (the old one is kept as .bak).
.PARAMETER SkipValidation
    Install even if the database or OLT check fails.
.PARAMETER Start
    Start the service after installing.

.EXAMPLE
    install-service.cmd -ServiceName VSOL-OLT1 -Start
.EXAMPLE
    install-service.cmd -ServiceName VSOL-OLT1 -OltIp 192.168.111.201 -SqlServer 192.168.7.52 -SqlUser svc_vsol_snmp_collector -StartupType AutomaticDelayed -Start
.EXAMPLE
    install-service.cmd -ServiceName VSOL-OLT1 -Account CONTOSO\svc-vsol -Email -Start
#>
[CmdletBinding()]
param(
    [ValidatePattern('^[A-Za-z0-9._-]{1,80}$')] [string]$ServiceName = 'VSOL-SNMP-Collector',
    [string]$DisplayName,
    [string]$Description = 'Polls a VSOL OLT over SNMP v2c (read-only) and stores the results in SQL Server.',
    [ValidateSet('Automatic', 'AutomaticDelayed', 'Manual', 'Disabled')] [string]$StartupType = 'Automatic',
    [string]$Account = 'Virtual',
    [pscredential]$Credential,
    [string]$InstanceName,
    [string]$OltIp,
    [string]$SqlServer,
    [string]$Database = 'SNMPDB',
    [string]$SqlUser,
    [switch]$WindowsAuth,
    [switch]$NoTrustServerCertificate,
    [switch]$Email,
    [switch]$Reconfigure,
    [switch]$SkipValidation,
    [switch]$Start
)

$ErrorActionPreference = 'Stop'
$Root = $PSScriptRoot
$Exe = Join-Path $Root 'VSOL.SNMP.Worker.exe'
$SettingsPath = Join-Path $Root 'appsettings.Production.json'

function Write-Step([string]$text) { Write-Host ''; Write-Host "== $text" -ForegroundColor Cyan }

function Read-Value([string]$prompt, [string]$default, [switch]$Required) {
    while ($true) {
        $label = if ($default) { "$prompt [$default]" } else { $prompt }
        $value = Read-Host -Prompt $label
        if (-not $value) { $value = $default }
        if ($value -or -not $Required) { return $value }
        Write-Host '  A value is required.' -ForegroundColor Yellow
    }
}

function Read-Secret([string]$prompt) {
    while ($true) {
        $secure = Read-Host -Prompt $prompt -AsSecureString
        $bstr = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($secure)
        try { $plain = [Runtime.InteropServices.Marshal]::PtrToStringBSTR($bstr) }
        finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr) }
        if ($plain) { return $plain }
        Write-Host '  A value is required.' -ForegroundColor Yellow
    }
}

function Test-IsAdmin {
    $principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
    $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

# Account kinds: Virtual, Builtin (LocalService/NetworkService/LocalSystem), Gmsa, User.
function Resolve-ServiceAccount([string]$account, [string]$serviceName) {
    switch -Regex ($account) {
        '^(|Virtual)$'                 { return @{ Kind = 'Virtual'; Name = "NT SERVICE\$serviceName"; AclName = "NT SERVICE\$serviceName" } }
        '^(LocalSystem|System)$'       { return @{ Kind = 'Builtin'; Name = 'LocalSystem'; AclName = $null } }
        '^(NT AUTHORITY\\)?LocalService$'   { return @{ Kind = 'Builtin'; Name = 'NT AUTHORITY\LocalService'; AclName = 'NT AUTHORITY\LocalService' } }
        '^(NT AUTHORITY\\)?NetworkService$' { return @{ Kind = 'Builtin'; Name = 'NT AUTHORITY\NetworkService'; AclName = 'NT AUTHORITY\NetworkService' } }
        '\$$'                          { return @{ Kind = 'Gmsa'; Name = $account; AclName = $account } }
        default {
            if ($account -notmatch '\\|@') { $account = ".\$account" }   # local user
            return @{ Kind = 'User'; Name = $account; AclName = ($account -replace '^\.\\', "$env:COMPUTERNAME\") }
        }
    }
}

function Grant-LogonAsService([string]$account) {
    if (-not ('VsolLsa' -as [type])) {
        Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Principal;
public static class VsolLsa {
    [StructLayout(LayoutKind.Sequential)] struct LSA_UNICODE_STRING { public ushort Length; public ushort MaximumLength; public IntPtr Buffer; }
    [StructLayout(LayoutKind.Sequential)] struct LSA_OBJECT_ATTRIBUTES { public int Length; public IntPtr RootDirectory; public IntPtr ObjectName; public int Attributes; public IntPtr SecurityDescriptor; public IntPtr SecurityQualityOfService; }
    [DllImport("advapi32.dll")] static extern uint LsaOpenPolicy(IntPtr systemName, ref LSA_OBJECT_ATTRIBUTES attributes, int access, out IntPtr policy);
    [DllImport("advapi32.dll")] static extern uint LsaAddAccountRights(IntPtr policy, byte[] sid, LSA_UNICODE_STRING[] rights, int count);
    [DllImport("advapi32.dll")] static extern uint LsaClose(IntPtr policy);
    [DllImport("advapi32.dll")] static extern int LsaNtStatusToWinError(uint status);
    public static void Grant(string account, string right) {
        var sid = (SecurityIdentifier)new NTAccount(account).Translate(typeof(SecurityIdentifier));
        var bytes = new byte[sid.BinaryLength]; sid.GetBinaryForm(bytes, 0);
        var attributes = new LSA_OBJECT_ATTRIBUTES();
        IntPtr policy;
        uint status = LsaOpenPolicy(IntPtr.Zero, ref attributes, 0x00000810, out policy); // CREATE_ACCOUNT | LOOKUP_NAMES
        if (status != 0) throw new Win32Exception(LsaNtStatusToWinError(status));
        var name = new LSA_UNICODE_STRING { Buffer = Marshal.StringToHGlobalUni(right), Length = (ushort)(right.Length * 2), MaximumLength = (ushort)(right.Length * 2 + 2) };
        try {
            status = LsaAddAccountRights(policy, bytes, new[] { name }, 1);
            if (status != 0) throw new Win32Exception(LsaNtStatusToWinError(status));
        } finally { Marshal.FreeHGlobal(name.Buffer); LsaClose(policy); }
    }
}
'@
    }
    [VsolLsa]::Grant($account, 'SeServiceLogonRight')
}

function New-ConnectionString {
    $builder = New-Object System.Data.SqlClient.SqlConnectionStringBuilder
    $builder['Data Source'] = $(if ($SqlServer) { $SqlServer } else { Read-Value 'SQL Server name or IP' -Required })
    $builder['Initial Catalog'] = $Database
    if ($WindowsAuth) {
        $builder['Integrated Security'] = $true
    } else {
        $builder['User ID'] = $(if ($SqlUser) { $SqlUser } else { Read-Value 'SQL login' 'svc_vsol_snmp_collector' -Required })
        $builder['Password'] = Read-Secret "Password for SQL login $($builder['User ID']) (hidden)"
    }
    if (-not $NoTrustServerCertificate) { $builder['TrustServerCertificate'] = $true }
    $builder.ConnectionString
}

function New-ProductionSettings {
    $defaults = Get-Content (Join-Path $Root 'appsettings.json') -Raw | ConvertFrom-Json

    $instance = $(if ($InstanceName) { $InstanceName } else { Read-Value 'Instance name (unique per OLT)' $defaults.Polling.InstanceName -Required })
    do {
        $ip = $(if ($OltIp) { $OltIp } else { Read-Value 'OLT IP address' $defaults.Snmp.TargetIp -Required })
        $ipOk = [Net.IPAddress]::TryParse($ip, [ref]$null)
        if (-not $ipOk) { Write-Host "  '$ip' is not an IP address." -ForegroundColor Yellow; $script:OltIp = $null }
    } until ($ipOk)

    $settings = [ordered]@{
        Polling           = [ordered]@{ InstanceName = $instance }
        Snmp              = [ordered]@{ TargetIp = $ip; Community = (Read-Secret 'SNMP read-only community (hidden)') }
        ConnectionStrings = [ordered]@{ SnmpDb = (New-ConnectionString) }
    }

    if ($Email -or ((Read-Value 'Set up e-mail alerts now? (y/N)' 'N') -match '^[Yy]')) {
        $recipients = @((Read-Value 'Send alerts to (comma-separated e-mail addresses)' -Required) -split '[,;]' | ForEach-Object { $_.Trim() } | Where-Object { $_ })
        $smtp = [ordered]@{
            Host      = (Read-Value 'SMTP server' -Required)
            Port      = [int](Read-Value 'SMTP port' '587' -Required)
            Username  = (Read-Value 'SMTP login (empty if none)')
        }
        if ($smtp.Username) { $smtp.Password = Read-Secret "SMTP password for $($smtp.Username) (hidden)" }
        $smtp.FromEmail = Read-Value 'Sender address (From)' -Required
        $settings.SmtpEmail = $smtp
        $settings.Notifications = [ordered]@{ Enabled = $true; Recipients = $recipients }
    }

    if (Test-Path $SettingsPath) { Copy-Item $SettingsPath "$SettingsPath.bak" -Force }
    $json = $settings | ConvertTo-Json -Depth 5
    [IO.File]::WriteAllText($SettingsPath, $json, (New-Object Text.UTF8Encoding($false)))
    Write-Host "  Wrote $SettingsPath"
}

function Invoke-Icacls([string[]]$arguments) {
    $output = & icacls.exe @arguments 2>&1
    if ($LASTEXITCODE -ne 0) { throw "icacls $($arguments -join ' ') failed: $output" }
}

function Install-Collector {
    if (-not (Test-IsAdmin)) { throw 'Run this in an elevated prompt (right-click > Run as Administrator).' }
    if (-not (Test-Path $Exe)) { throw "VSOL.SNMP.Worker.exe not found in $Root. Run this script from the publish folder." }
    if (Get-Service -Name $ServiceName -ErrorAction SilentlyContinue) {
        throw "Service $ServiceName already exists. Remove it first: uninstall-service.cmd -ServiceName $ServiceName"
    }
    $acct = Resolve-ServiceAccount $Account $ServiceName
    if ($acct.Kind -eq 'User' -and -not $Credential) {
        $Credential = Get-Credential -UserName $acct.Name -Message "Password for the service account $($acct.Name)"
    }
    if (-not $DisplayName) { $DisplayName = "VSOL SNMP Collector ($ServiceName)" }

    Write-Step 'Settings (appsettings.Production.json)'
    if ((Test-Path $SettingsPath) -and -not $Reconfigure) {
        Write-Host '  Using the existing file. Use -Reconfigure to write a new one.'
    } else {
        New-ProductionSettings
    }

    Write-Step 'Checking settings, database and OLT'
    & $Exe --validate
    $code = $LASTEXITCODE
    if ($code -ne 0) {
        $reason = switch ($code) { 2 { 'a setting is missing or invalid' } 3 { 'the database or OLT check failed' } default { "exit code $code" } }
        if ($SkipValidation) { Write-Host "  Check failed ($reason); continuing because of -SkipValidation." -ForegroundColor Yellow }
        else { throw "Check failed: $reason. Fix appsettings.Production.json (or run again with -Reconfigure), or use -SkipValidation." }
    }
    $production = Get-Content $SettingsPath -Raw | ConvertFrom-Json
    if ($production.Notifications.Enabled) {
        Write-Step 'Sending a test e-mail'
        & $Exe --test-email
        if ($LASTEXITCODE -ne 0) { Write-Host '  Test e-mail failed; the service is installed anyway. Check the SmtpEmail settings.' -ForegroundColor Yellow }
    }
    if ($acct.Kind -eq 'User' -and $WindowsAuth) {
        Write-Host "  Note: the check above ran as $env:USERNAME. SQL access for $($acct.Name) is checked when the service starts." -ForegroundColor Yellow
    }

    Write-Step "Creating service $ServiceName"
    $params = @{
        Name = $ServiceName; BinaryPathName = "`"$Exe`""; DisplayName = $DisplayName; Description = $Description
        StartupType = $(if ($StartupType -eq 'AutomaticDelayed') { 'Automatic' } else { $StartupType })
    }
    if ($acct.Kind -eq 'User') { $params.Credential = $Credential }
    New-Service @params | Out-Null
    try {
        if ($acct.Kind -in 'Virtual', 'Gmsa' -or ($acct.Kind -eq 'Builtin' -and $acct.Name -ne 'LocalSystem')) {
            # '""' passes an empty password to sc.exe (these accounts have none).
            $out = & sc.exe config $ServiceName obj= $acct.Name password= '""' 2>&1
            if ($LASTEXITCODE -ne 0) { throw "Setting the account failed: $out" }
        }
        if ($acct.Kind -in 'User', 'Gmsa') { Grant-LogonAsService $acct.Name; Write-Host "  Granted 'Log on as a service' to $($acct.Name)" }
        if ($StartupType -eq 'AutomaticDelayed') { & sc.exe config $ServiceName start= delayed-auto | Out-Null }
        & sc.exe failure $ServiceName reset= 86400 actions= restart/60000/restart/60000/restart/60000 | Out-Null
        Write-Host "  Account: $($acct.Name); startup: $StartupType; restart on failure after 60 s"

        Write-Step 'Permissions'
        $logs = Join-Path $Root 'logs'
        New-Item -ItemType Directory -Force -Path $logs | Out-Null
        if ($acct.AclName) {
            Invoke-Icacls @($Root, '/grant', "$($acct.AclName):(OI)(CI)RX", '/Q')
            Invoke-Icacls @($logs, '/grant', "$($acct.AclName):(OI)(CI)M", '/Q')
            Invoke-Icacls @($SettingsPath, '/inheritance:r', '/grant:r', '*S-1-5-32-544:F', '*S-1-5-18:F', "$($acct.AclName):R", '/Q')
        } else {
            Invoke-Icacls @($SettingsPath, '/inheritance:r', '/grant:r', '*S-1-5-32-544:F', '*S-1-5-18:F', '/Q')
        }
        if (Test-Path "$SettingsPath.bak") { Invoke-Icacls @("$SettingsPath.bak", '/inheritance:r', '/grant:r', '*S-1-5-32-544:F', '*S-1-5-18:F', '/Q') }
        Write-Host '  Folder: read; logs: write; appsettings.Production.json: Administrators, SYSTEM and the service only'
    } catch {
        Write-Host "  Install failed; removing the half-created service $ServiceName." -ForegroundColor Yellow
        & sc.exe delete $ServiceName | Out-Null
        throw
    }

    if ($Start) {
        Write-Step "Starting $ServiceName"
        Start-Service -Name $ServiceName
        (Get-Service -Name $ServiceName).WaitForStatus('Running', [TimeSpan]::FromSeconds(30))
        Write-Host '  Running. The first poll finishes in about a minute.'
    }

    Write-Step 'Done'
    Write-Host "  Service : $ServiceName ($DisplayName)"
    Write-Host "  Folder  : $Root"
    Write-Host "  Logs    : $logs"
    Write-Host "  Status  : Get-Service $ServiceName"
    if (-not $Start) { Write-Host "  Start   : Start-Service $ServiceName" }
    Write-Host "  Remove  : uninstall-service.cmd -ServiceName $ServiceName"
}

# Dot-sourcing (". .\install-service.ps1") loads the functions without installing (used by tests).
if ($MyInvocation.InvocationName -ne '.') {
    try { Install-Collector }
    catch { Write-Host ''; Write-Host "ERROR: $($_.Exception.Message)" -ForegroundColor Red; exit 1 }
}
