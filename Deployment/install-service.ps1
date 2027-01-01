<#
.SYNOPSIS
    Installs the VSOL SNMP Collector in this folder as a Windows Service.

.DESCRIPTION
    Run from the publish folder in an elevated prompt (Run as Administrator), usually through install-service.cmd.
    The service runs from this folder, so copy the folder to its final place first (for example C:\Services\VSOL-OLT1).

    Steps:
      1. Completes appsettings.Production.json. The publish folder ships it with <...> placeholders: values you
         already replaced are kept, parameters override, and only what is still a placeholder is asked for.
         Passwords and the SNMP community are typed hidden and never shown. -Reconfigure asks for everything again.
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
    Ask for every value again, ignoring what is in appsettings.Production.json (the old file is kept as .bak).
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
$UseExisting = $true                                    # keep values already filled in the settings file
$DatabaseGiven = $PSBoundParameters.ContainsKey('Database')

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

# The shipped appsettings.Production.json marks values to replace as <...>.
function Test-Placeholder($value) { $null -ne $value -and "$value" -match '<[^<>]+>' }

# A value from the existing file that is filled in (not empty, no placeholder); $null otherwise.
function Get-Filled($value) { if ($UseExisting -and $value -and -not (Test-Placeholder $value)) { "$value" } else { $null } }

function Read-Settings {
    if (Test-Path $SettingsPath) { Get-Content $SettingsPath -Raw | ConvertFrom-Json } else { $null }
}

# OLTs listed in appsettings.json "SNMPDevices" (empty for older single-OLT configurations).
function Get-Devices {
    $app = Get-Content (Join-Path $Root 'appsettings.json') -Raw | ConvertFrom-Json
    @($app.SNMPDevices | Where-Object { $_ -and $_.Enabled -ne $false })
}

# True when at least one device has no CommunityName of its own (in appsettings.json or, same position,
# in appsettings.Production.json), so the shared Snmp:Community is needed.
function Test-NeedsSharedCommunity($file) {
    $app = Get-Content (Join-Path $Root 'appsettings.json') -Raw | ConvertFrom-Json
    $all = @($app.SNMPDevices)
    for ($i = 0; $i -lt $all.Count; $i++) {
        if ($all[$i].Enabled -eq $false) { continue }
        $own = $all[$i].CommunityName
        if (-not $own -and $file -and $file.SNMPDevices -and $i -lt @($file.SNMPDevices).Count) { $own = @($file.SNMPDevices)[$i].CommunityName }
        if (-not $own -or (Test-Placeholder $own)) { return $true }
    }
    $false
}

# Settings that still need a value before the service can run (same rules as the Worker's placeholder check).
function Get-MissingSettings($file) {
    if (-not $file) { return @('(file missing)') }
    $missing = @()
    if ((Get-Devices).Count -gt 0) {
        # OLT addresses and names are in appsettings.json; only the community may be needed here.
        if ((Test-NeedsSharedCommunity $file) -and (-not $file.Snmp.Community -or (Test-Placeholder $file.Snmp.Community))) { $missing += 'Snmp:Community' }
    } else {
        if (-not $file.Polling.InstanceName -or (Test-Placeholder $file.Polling.InstanceName)) { $missing += 'Polling:InstanceName' }
        if (-not $file.Snmp.TargetIp -or (Test-Placeholder $file.Snmp.TargetIp)) { $missing += 'Snmp:TargetIp' }
        if (-not $file.Snmp.Community -or (Test-Placeholder $file.Snmp.Community)) { $missing += 'Snmp:Community' }
    }
    if (-not $file.ConnectionStrings.SnmpDb -or (Test-Placeholder $file.ConnectionStrings.SnmpDb)) { $missing += 'ConnectionStrings:SnmpDb' }
    if ($file.Notifications.Enabled) {
        foreach ($key in 'Host', 'Username', 'Password', 'FromEmail') {
            if (Test-Placeholder $file.SmtpEmail.$key) { $missing += "SmtpEmail:$key" }
        }
        if (-not @($file.Notifications.Recipients | Where-Object { $_ -and -not (Test-Placeholder $_) }).Count) { $missing += 'Notifications:Recipients' }
    }
    $missing
}

function New-ConnectionString($existing) {
    # Parse through the constructor: in PowerShell "$builder.ConnectionString = ..." sets a dictionary key instead.
    $builder = New-Object System.Data.SqlClient.SqlConnectionStringBuilder
    if ($existing) {
        try { $builder = New-Object System.Data.SqlClient.SqlConnectionStringBuilder -ArgumentList ([string]$existing) }
        catch { Write-Host '  The connection string in the file could not be read; entering it again.' -ForegroundColor Yellow }
    }

    if ($SqlServer) { $builder['Data Source'] = $SqlServer }
    elseif (-not (Get-Filled $builder.DataSource)) { $builder['Data Source'] = Read-Value 'SQL Server name or IP' -Required }
    if ($DatabaseGiven -or -not (Get-Filled $builder.InitialCatalog)) {
        $builder['Initial Catalog'] = $Database
    }
    if ($WindowsAuth) {
        $builder['Integrated Security'] = $true
        [void]$builder.Remove('User ID'); [void]$builder.Remove('Password')
    } elseif (-not $builder.IntegratedSecurity) {
        $oldUser = $builder.UserID
        if ($SqlUser) { $builder['User ID'] = $SqlUser }
        elseif (-not (Get-Filled $builder.UserID)) { $builder['User ID'] = Read-Value 'SQL login' 'svc_vsol_snmp_collector' -Required }
        if ($builder.UserID -ne $oldUser -or -not (Get-Filled $builder.Password)) {
            $builder['Password'] = Read-Secret "Password for SQL login $($builder.UserID) (hidden)"
        }
    }
    if (-not $NoTrustServerCertificate) { $builder['TrustServerCertificate'] = $true }
    $login = if ($builder.IntegratedSecurity) { 'Windows login of the service account' } else { "login $($builder.UserID)" }
    Write-Host "  SQL: server $($builder.DataSource), database $($builder.InitialCatalog), $login"
    $builder.ConnectionString
}

# Writes appsettings.Production.json. Values already filled in the file are kept ($UseExisting), parameters win,
# and only what is still missing or a <...> placeholder is asked for.
function New-ProductionSettings($file) {
    $defaults = Get-Content (Join-Path $Root 'appsettings.json') -Raw | ConvertFrom-Json
    $devices = @(Get-Devices)

    $settings = [ordered]@{
        _Instructions = 'Server-only settings written by install-service.cmd. Edit as Administrator, then Restart-Service. Never commit this file.'
    }

    if ($devices.Count -gt 0) {
        # Several OLTs in one service: addresses and names come from appsettings.json SNMPDevices.
        if ($InstanceName -or $OltIp) { Write-Host '  -InstanceName and -OltIp are ignored: the OLTs are listed in appsettings.json (SNMPDevices).' -ForegroundColor Yellow }
        foreach ($d in $devices) {
            $name = if ($d.Identifier) { $d.Identifier } elseif ($d.Identifer) { $d.Identifer } else { $d.InstanceName }
            Write-Host "  OLT: $name  $($d.TargetIp)  ($($d.InstanceName))"
        }
        $community = Get-Filled $file.Snmp.Community
        if (-not $community -and (Test-NeedsSharedCommunity $file)) { $community = Read-Secret 'SNMP read-only community for the OLTs (hidden)' }
        if ($community) { $settings.Snmp = [ordered]@{ Community = $community } }
        if ($file.SNMPDevices) { $settings.SNMPDevices = @($file.SNMPDevices) }   # per-OLT communities, kept as they are
    } else {
        $instance = $InstanceName
        if (-not $instance) { $instance = Get-Filled $file.Polling.InstanceName }
        if (-not $instance) { $instance = Read-Value 'Instance name (unique per OLT)' $defaults.Polling.InstanceName -Required }
        Write-Host "  Instance: $instance"

        $ip = $OltIp
        if (-not $ip) { $ip = Get-Filled $file.Snmp.TargetIp }
        while (-not $ip -or -not [Net.IPAddress]::TryParse($ip, [ref]$null)) {
            if ($ip) { Write-Host "  '$ip' is not an IP address." -ForegroundColor Yellow }
            $ip = Read-Value 'OLT IP address' $defaults.Snmp.TargetIp -Required
        }
        Write-Host "  OLT IP: $ip"

        $community = Get-Filled $file.Snmp.Community
        if (-not $community) { $community = Read-Secret 'SNMP read-only community (hidden)' }
        $settings.Polling = [ordered]@{ InstanceName = $instance }
        $settings.Snmp = [ordered]@{ TargetIp = $ip; Community = $community }
    }

    $connection = Get-Filled $file.ConnectionStrings.SnmpDb
    if ($connection -and -not ($SqlServer -or $SqlUser -or $WindowsAuth)) { Write-Host '  SQL: connection string from the file' }
    else { $connection = New-ConnectionString $file.ConnectionStrings.SnmpDb }
    $settings.ConnectionStrings = [ordered]@{ SnmpDb = $connection }

    $emailOn = $Email -or ($UseExisting -and $file.Notifications.Enabled)
    if (-not $emailOn) { $emailOn = (Read-Value 'Set up e-mail alerts now? (y/N)' 'N') -match '^[Yy]' }
    if ($emailOn) {
        $recipients = @($file.Notifications.Recipients | Where-Object { Get-Filled $_ })
        if (-not $recipients.Count) {
            $recipients = @((Read-Value 'Send alerts to (comma-separated e-mail addresses)' -Required) -split '[,;]' | ForEach-Object { $_.Trim() } | Where-Object { $_ })
        }
        $smtp = [ordered]@{}
        $smtp.Host = Get-Filled $file.SmtpEmail.Host
        if (-not $smtp.Host) { $smtp.Host = Read-Value 'SMTP server' -Required }
        $port = Get-Filled $file.SmtpEmail.Port
        $smtp.Port = [int]$(if ($port) { $port } else { Read-Value 'SMTP port' '587' -Required })
        $smtp.EnableSsl = $(if ($null -ne $file.SmtpEmail.EnableSsl) { [bool]$file.SmtpEmail.EnableSsl } else { $true })
        $smtp.Username = Get-Filled $file.SmtpEmail.Username
        if (-not $smtp.Username) { $smtp.Username = "$(Read-Value 'SMTP login (empty if none)')" }
        if ($smtp.Username) {
            $smtp.Password = Get-Filled $file.SmtpEmail.Password
            if (-not $smtp.Password) { $smtp.Password = Read-Secret "SMTP password for $($smtp.Username) (hidden)" }
        }
        $smtp.FromEmail = Get-Filled $file.SmtpEmail.FromEmail
        if (-not $smtp.FromEmail) { $smtp.FromEmail = Read-Value 'Sender address (From)' -Required }
        $settings.Notifications = [ordered]@{ Enabled = $true; Recipients = $recipients }
        $settings.SmtpEmail = $smtp
        Write-Host "  E-mail alerts: on, to $($recipients -join ', ') via $($smtp.Host):$($smtp.Port)"
    } else {
        # Keep the e-mail section (with its placeholders) so it can be filled in later.
        $settings.Notifications = [ordered]@{ Enabled = $false; Recipients = @('<alert recipient e-mail>') }
        $settings.SmtpEmail = $(if ($file.SmtpEmail) { $file.SmtpEmail } else {
            [ordered]@{ Host = '<SMTP server>'; Port = 587; EnableSsl = $true; Username = '<SMTP login>'; Password = '<SMTP password>'; FromEmail = '<sender e-mail address>' } })
        Write-Host '  E-mail alerts: off'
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
    $file = Read-Settings
    $missing = @(Get-MissingSettings $file)
    $overrides = $InstanceName -or $OltIp -or $SqlServer -or $SqlUser -or $WindowsAuth -or $Email
    if ($Reconfigure) {
        $script:UseExisting = $false
        New-ProductionSettings $file
    } elseif ($missing.Count -eq 0 -and -not $overrides) {
        Write-Host '  All values are filled in; using the file as it is. Use -Reconfigure to enter them again.'
    } else {
        if ($missing.Count -gt 0 -and $file) { Write-Host "  Still to fill in: $($missing -join ', ')" }
        $script:UseExisting = $true
        New-ProductionSettings $file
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
            # No "password=" argument: sc.exe then passes a NULL password, which virtual accounts and gMSAs require
            # (an empty string fails with error 1057). LocalService and NetworkService accept NULL too.
            $out = & sc.exe config $ServiceName obj= $acct.Name 2>&1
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
