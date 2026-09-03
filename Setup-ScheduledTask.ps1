param(
    [int]$IntervalMinutes = 30,
    [switch]$Remove,
    [string]$TaskName = "MemoryOptimizer"
)

$ErrorActionPreference = "Stop"

if ($Remove) {
    $existing = Get-ScheduledTask -TaskName $TaskName -ErrorAction SilentlyContinue
    if ($existing) {
        Unregister-ScheduledTask -TaskName $TaskName -Confirm:$false
        Write-Host "Removed scheduled task: $TaskName" -ForegroundColor Green
    }
    else {
        Write-Host "Scheduled task not found: $TaskName"
    }
    return
}

$exe = Join-Path $PSScriptRoot "MemoryOptimizer.exe"
if (-not (Test-Path -LiteralPath $exe)) {
    Write-Host "MemoryOptimizer.exe not found next to this script." -ForegroundColor Red
    return
}

Get-ScheduledTask -TaskName $TaskName -ErrorAction SilentlyContinue |
    Unregister-ScheduledTask -Confirm:$false

$action = New-ScheduledTaskAction -Execute $exe -Argument "--memory" -WorkingDirectory $PSScriptRoot
$trigger = New-ScheduledTaskTrigger -Once -At (Get-Date).AddMinutes(1) -RepetitionInterval (New-TimeSpan -Minutes $IntervalMinutes)

$who = [System.Security.Principal.WindowsIdentity]::GetCurrent().Name
$isAdmin = ([System.Security.Principal.WindowsPrincipal][System.Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([System.Security.Principal.WindowsBuiltInRole]::Administrator)

if ($isAdmin) {
    $principal = New-ScheduledTaskPrincipal -UserId $who -LogonType Interactive -RunLevel Highest
    Write-Host "Registered with highest privileges." -ForegroundColor Green
}
else {
    $principal = New-ScheduledTaskPrincipal -UserId $who -LogonType Interactive
    Write-Host "Registered with normal privileges. Run this script as administrator for full effect." -ForegroundColor Yellow
}

$settings = New-ScheduledTaskSettingsSet -StartWhenAvailable -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -ExecutionTimeLimit (New-TimeSpan -Minutes 10)

Register-ScheduledTask -TaskName $TaskName -Action $action -Trigger $trigger -Principal $principal -Settings $settings -Description "Run MemoryOptimizer.exe --memory every $IntervalMinutes minutes." -Force | Out-Null

Write-Host "Scheduled task '$TaskName' created. It runs every $IntervalMinutes minutes." -ForegroundColor Green
