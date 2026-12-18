<#
.SYNOPSIS
    Collects health data from this Windows server and sends it to the Server Health Monitor API.

.DESCRIPTION
    Gathers CPU, memory, uptime, disk space, the status of chosen services, whether
    this server can reach other systems on given ports, and the age of the newest
    backup file. Sends it all as one JSON health check to POST /api/checks.

    If the API can't be reached, the check is saved to a local queue folder and
    sent on the next run, so no data is lost during an outage ("store and forward").

    Works in Windows PowerShell 5.1 and PowerShell 7.

.PARAMETER ApiUrl
    Base address of the API, for example http://monitor-01:5000. Leave out to only
    collect (prints the JSON, or saves it with -OutFile).

.PARAMETER ApiKey
    Shared key the API expects in the X-Api-Key header, if one is configured.

.PARAMETER Services
    Windows service names that should always be running, for example W3SVC,MSSQLSERVER.

.PARAMETER PortTargets
    Systems this server depends on, as host:port, for example sql-01:1433,auth-01:443.

.PARAMETER BackupPath
    Folder where this server's backup files land. The newest file's age and size are checked.

.PARAMETER OutFile
    Also save the JSON to this file (handy for testing).

.EXAMPLE
    .\Invoke-HealthCheck.ps1 -ApiUrl http://monitor-01:5000 -Services W3SVC -PortTargets sql-01:1433 -BackupPath D:\Backups

.EXAMPLE
    .\Invoke-HealthCheck.ps1 -OutFile .\sample-check.json
    Collects only and saves the JSON so you can see exactly what would be sent.
#>
[CmdletBinding()]
param(
    [string]$ApiUrl,
    [string]$ApiKey,
    [string[]]$Services = @(),
    [string[]]$PortTargets = @(),
    [string]$BackupPath,
    [string]$OutFile,
    [string]$QueueFolder = (Join-Path -Path $PSScriptRoot -ChildPath 'queue'),
    [int]$PortTimeoutMs = 2000
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

# When run from Task Scheduler with -File, "A,B" arrives as one string. Split it back into a list.
$Services = @($Services | ForEach-Object { $_ -split ',' } | ForEach-Object { $_.Trim() } | Where-Object { $_ })
$PortTargets = @($PortTargets | ForEach-Object { $_ -split ',' } | ForEach-Object { $_.Trim() } | Where-Object { $_ })

#region Collection functions

function Get-CpuPercent {
    # Average load across all processors, as reported by Windows.
    $load = Get-CimInstance -ClassName Win32_Processor | Measure-Object -Property LoadPercentage -Average
    [math]::Round([double]$load.Average, 1)
}

function Get-OsInfo {
    $os = Get-CimInstance -ClassName Win32_OperatingSystem
    $memoryUsedPercent = (1 - ($os.FreePhysicalMemory / $os.TotalVisibleMemorySize)) * 100
    $uptime = (Get-Date) - $os.LastBootUpTime

    [pscustomobject]@{
        MemoryPercent = [math]::Round($memoryUsedPercent, 1)
        UptimeHours   = [math]::Round($uptime.TotalHours, 1)
    }
}

function Get-DiskReading {
    # DriveType 3 = local fixed disks. Skips DVD drives, USB sticks and mapped network drives.
    Get-CimInstance -ClassName Win32_LogicalDisk -Filter 'DriveType = 3' |
        Where-Object { $_.Size -gt 0 } |
        ForEach-Object {
            [ordered]@{
                drive  = $_.DeviceID
                sizeGb = [math]::Round($_.Size / 1GB, 2)
                freeGb = [math]::Round($_.FreeSpace / 1GB, 2)
            }
        }
}

function Get-ServiceReading {
    param([string[]]$Name)

    foreach ($serviceName in $Name) {
        $service = Get-Service -Name $serviceName -ErrorAction SilentlyContinue
        $status = 'NotFound'
        if ($service) { $status = $service.Status.ToString() }

        [ordered]@{
            name   = $serviceName
            status = $status
        }
    }
}

function Test-TcpPort {
    <# Tries to open a TCP connection. Returns whether it worked and how long it took. #>
    param(
        [string]$ComputerName,
        [int]$Port,
        [int]$TimeoutMs
    )

    $client = [System.Net.Sockets.TcpClient]::new()
    $timer = [System.Diagnostics.Stopwatch]::StartNew()
    $reachable = $false
    try {
        $attempt = $client.ConnectAsync($ComputerName, $Port)
        if ($attempt.Wait($TimeoutMs)) { $reachable = $client.Connected }
    }
    catch {
        # Connection refused, name not found, etc. All mean "not reachable".
        $reachable = $false
    }
    finally {
        $timer.Stop()
        $client.Dispose()
    }

    $latency = $null
    if ($reachable) { $latency = [math]::Round($timer.Elapsed.TotalMilliseconds, 1) }

    [ordered]@{
        target    = $ComputerName
        port      = $Port
        reachable = $reachable
        latencyMs = $latency
    }
}

function Get-PortReading {
    param([string[]]$Target, [int]$TimeoutMs)

    foreach ($entry in $Target) {
        # Split on the last colon so "host:1433" -> host, 1433
        $separator = $entry.LastIndexOf(':')
        $port = 0
        if ($separator -lt 1 -or -not [int]::TryParse($entry.Substring($separator + 1), [ref]$port)) {
            Write-Warning "Skipping '$entry': use the format host:port, for example sql-01:1433."
            continue
        }
        $hostName = $entry.Substring(0, $separator)
        Test-TcpPort -ComputerName $hostName -Port $port -TimeoutMs $TimeoutMs
    }
}

function Get-BackupReading {
    param([string]$Path)

    $newest = $null
    if (Test-Path -Path $Path) {
        $newest = Get-ChildItem -Path $Path -File -ErrorAction SilentlyContinue |
            Sort-Object -Property LastWriteTimeUtc -Descending |
            Select-Object -First 1
    }

    $lastBackupUtc = $null
    $sizeMb = $null
    if ($newest) {
        $lastBackupUtc = $newest.LastWriteTimeUtc.ToString('o')
        $sizeMb = [math]::Round($newest.Length / 1MB, 2)
    }

    [ordered]@{
        path             = $Path
        lastBackupUtc    = $lastBackupUtc   # null = no backup files found
        lastBackupSizeMb = $sizeMb
    }
}

#endregion

#region Sending

function Send-HealthCheck {
    param([string]$Url, [string]$Key, [string]$Json)

    $headers = @{}
    if ($Key) { $headers['X-Api-Key'] = $Key }

    $endpoint = $Url.TrimEnd('/') + '/api/checks'
    Invoke-RestMethod -Uri $endpoint -Method Post -Body $Json -ContentType 'application/json' `
        -Headers $headers -TimeoutSec 15 | Out-Null
}

function Send-QueuedCheck {
    <# Resends checks saved during an earlier outage, oldest first. Stops at the first failure. #>
    param([string]$Url, [string]$Key, [string]$Folder)

    if (-not (Test-Path -Path $Folder)) { return }

    $queued = @(Get-ChildItem -Path $Folder -Filter '*.json' | Sort-Object -Property Name)
    foreach ($file in $queued) {
        try {
            Send-HealthCheck -Url $Url -Key $Key -Json (Get-Content -Path $file.FullName -Raw)
            Remove-Item -Path $file.FullName
            Write-Verbose "Resent queued check $($file.Name)"
        }
        catch {
            Write-Verbose "API still unreachable; leaving $($queued.Count) queued checks for next run."
            return
        }
    }
}

#endregion

# ---- Collect -------------------------------------------------------------------
$osInfo = Get-OsInfo

$backup = $null
if ($BackupPath) { $backup = Get-BackupReading -Path $BackupPath }

$check = [ordered]@{
    serverName     = $env:COMPUTERNAME.ToLowerInvariant()
    collectedAtUtc = (Get-Date).ToUniversalTime().ToString('o')
    cpuPercent     = Get-CpuPercent
    memoryPercent  = $osInfo.MemoryPercent
    uptimeHours    = $osInfo.UptimeHours
    disks          = @(Get-DiskReading)
    services       = @(Get-ServiceReading -Name $Services)
    ports          = @(Get-PortReading -Target $PortTargets -TimeoutMs $PortTimeoutMs)
    backup         = $backup
}

$json = $check | ConvertTo-Json -Depth 5

if ($OutFile) {
    $json | Set-Content -Path $OutFile -Encoding UTF8
    Write-Verbose "Saved health check to $OutFile"
}

if (-not $ApiUrl) {
    # Collect-only mode: show what would be sent.
    Write-Output $json
    return
}

# ---- Send ----------------------------------------------------------------------
Send-QueuedCheck -Url $ApiUrl -Key $ApiKey -Folder $QueueFolder

try {
    Send-HealthCheck -Url $ApiUrl -Key $ApiKey -Json $json
    Write-Output "Sent health check for $($check.serverName) at $($check.collectedAtUtc)."
}
catch {
    New-Item -ItemType Directory -Path $QueueFolder -Force | Out-Null
    $queueFile = Join-Path -Path $QueueFolder -ChildPath ('{0}.json' -f (Get-Date).ToUniversalTime().ToString('yyyyMMdd-HHmmss'))
    $json | Set-Content -Path $queueFile -Encoding UTF8
    Write-Warning "Couldn't reach the API ($($_.Exception.Message)). Saved to $queueFile and will resend next run."
    exit 1
}
