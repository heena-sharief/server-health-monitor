<#
.SYNOPSIS
    Sets up a Windows scheduled task that runs Invoke-HealthCheck.ps1 every few minutes.

.DESCRIPTION
    Run once on each server you want to monitor, from an elevated (Run as administrator)
    PowerShell window. The task runs as SYSTEM, so it keeps working when nobody is signed in.
    Re-running the script updates the existing task.

    Note: the API key is stored in the task's arguments, which local administrators can see.

.EXAMPLE
    .\Register-HealthCheckTask.ps1 -ApiUrl http://monitor-01:5000 -Services W3SVC -PortTargets sql-01:1433 -BackupPath D:\Backups

.EXAMPLE
    .\Register-HealthCheckTask.ps1 -ApiUrl http://monitor-01:5000 -WhatIf
    Shows what would be registered without changing anything.
#>
#Requires -RunAsAdministrator
[CmdletBinding(SupportsShouldProcess)]
param(
    [Parameter(Mandatory)]
    [string]$ApiUrl,
    [string]$ApiKey,
    [string[]]$Services = @(),
    [string[]]$PortTargets = @(),
    [string]$BackupPath,
    [ValidateRange(5, 1440)]
    [int]$EveryMinutes = 15,
    [string]$TaskName = 'Server Health Monitor'
)

$ErrorActionPreference = 'Stop'

$collector = Join-Path -Path $PSScriptRoot -ChildPath 'Invoke-HealthCheck.ps1'
if (-not (Test-Path -Path $collector)) {
    throw "Can't find $collector. Keep this script in the same folder as Invoke-HealthCheck.ps1."
}

# Build the command line the task will run.
$arguments = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$collector`"", '-ApiUrl', "`"$ApiUrl`"")
if ($ApiKey) { $arguments += @('-ApiKey', "`"$ApiKey`"") }
if ($Services) { $arguments += @('-Services', "`"$($Services -join ',')`"") }
if ($PortTargets) { $arguments += @('-PortTargets', "`"$($PortTargets -join ',')`"") }
if ($BackupPath) { $arguments += @('-BackupPath', "`"$BackupPath`"") }

$action = New-ScheduledTaskAction -Execute 'powershell.exe' -Argument ($arguments -join ' ')

# Start a minute from now, then repeat every $EveryMinutes minutes.
$trigger = New-ScheduledTaskTrigger -Once -At (Get-Date).AddMinutes(1) `
    -RepetitionInterval (New-TimeSpan -Minutes $EveryMinutes)

$principal = New-ScheduledTaskPrincipal -UserId 'SYSTEM' -LogonType ServiceAccount -RunLevel Highest

# Kill a stuck run after 5 minutes, catch up after a reboot, and never run two copies at once.
$settings = New-ScheduledTaskSettingsSet -ExecutionTimeLimit (New-TimeSpan -Minutes 5) `
    -StartWhenAvailable -MultipleInstances IgnoreNew

if ($PSCmdlet.ShouldProcess($TaskName, "Register scheduled task running every $EveryMinutes minutes")) {
    Register-ScheduledTask -TaskName $TaskName -Action $action -Trigger $trigger -Principal $principal `
        -Settings $settings -Description 'Sends server health checks to the Server Health Monitor API.' -Force | Out-Null

    Write-Output "Registered '$TaskName' to run every $EveryMinutes minutes."
    Write-Output "Test it now with: Start-ScheduledTask -TaskName '$TaskName'"
}
