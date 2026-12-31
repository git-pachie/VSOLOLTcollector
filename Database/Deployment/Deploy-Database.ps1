<#
.SYNOPSIS
    Deploys the VSOL SNMP schema to SQL Server. Safe to run repeatedly.

.DESCRIPTION
    Runs Tables, Indexes, Views, StoredProcedures and Security (roles) scripts in that order (files sorted by name
    within each folder). Logins are not created; see Create-Logins.template.sql.
    Tables and indexes are created only if missing; views and procedures use CREATE OR ALTER.
    The script never drops tables or deletes data.

.PARAMETER ConnectionString
    SQL Server connection string. If omitted, ConnectionStrings:SnmpDb is read from the Discovery project's
    user-secrets (development only).

.EXAMPLE
    .\Deploy-Database.ps1
    .\Deploy-Database.ps1 -ConnectionString $env:VSOL_ConnectionStrings__SnmpDb
#>
param([string]$ConnectionString)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot

if (-not $ConnectionString) {
    $project = Join-Path (Split-Path -Parent $root) 'VSOL.SNMP.Discovery\VSOL.SNMP.Discovery.csproj'
    $line = dotnet user-secrets list --project $project | Where-Object { $_ -like 'ConnectionStrings:SnmpDb = *' }
    if (-not $line) { throw 'No -ConnectionString given and ConnectionStrings:SnmpDb is not in user-secrets.' }
    $ConnectionString = $line -replace '^ConnectionStrings:SnmpDb = ', ''
}

$files = foreach ($folder in 'Tables', 'Indexes', 'Views', 'StoredProcedures', 'Security') {
    Get-ChildItem (Join-Path $root $folder) -Filter *.sql | Sort-Object Name
}

$connection = New-Object System.Data.SqlClient.SqlConnection $ConnectionString
$connection.Open()
try {
    foreach ($file in $files) {
        $text = Get-Content $file.FullName -Raw
        $batches = [regex]::Split($text, '(?im)^\s*GO\s*$') | Where-Object { $_.Trim() }
        foreach ($batch in $batches) {
            $command = $connection.CreateCommand()
            $command.CommandText = $batch
            $command.CommandTimeout = 300
            [void]$command.ExecuteNonQuery()
        }
        Write-Host "Applied $($file.Directory.Name)\$($file.Name) ($($batches.Count) batches)"
    }
}
finally {
    $connection.Close()
}
Write-Host 'Deployment complete.'
