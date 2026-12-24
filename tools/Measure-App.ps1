#requires -Version 7.4
<#
.SYNOPSIS
Measure CPU and memory of the Release app and installed services once retained history has filled.
.DESCRIPTION
Runs a portable copy of the existing Release build with this user's settings, then compares the result with the
first run of the same length. Delete artifacts/perf/baseline-*.json to start a new baseline.
.EXAMPLE
./tools/Measure-App.ps1
.EXAMPLE
./tools/Measure-App.ps1 -Trace
.EXAMPLE
./tools/Measure-App.ps1 -WarmupSeconds 20 -MeasureSeconds 20
#>
[CmdletBinding()]
param(
    # Retained history dominates private memory, so the default outlasts the one-hour maximum retention.
    [ValidateRange(5, 86400)][int]$WarmupSeconds = 3900,
    [ValidateRange(10, 3600)][int]$MeasureSeconds = 300,
    [ValidateRange(1, 100)][int]$TolerancePercent = 10,
    # After measuring, record runtime counters, CPU and allocation traces, then a heap dump.
    [switch]$Trace
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$build = Join-Path $root 'src/WinMon/bin/Release/net10.0-windows/win-x64'
if (!(Test-Path (Join-Path $build 'WinMon.exe'))) { throw 'Build src/WinMon in Release first.' }
if ($Trace) { $null = Get-Command dotnet-trace, dotnet-counters, dotnet-gcdump -ErrorAction Stop }
if (Get-Process WinMon -ErrorAction SilentlyContinue) { throw 'Close WinMon first; only one monitor can run.' }

$run = Join-Path $root "artifacts/perf/$(Get-Date -Format 'yyyyMMdd-HHmmss')"
$app = Join-Path $run 'app'
New-Item $app -ItemType Directory -Force | Out-Null

function Get-Reading([int[]]$Id) {
    # Win32_Process exposes service counters without elevation, unlike Get-Process.
    $filter = ($Id | ForEach-Object { "ProcessId=$_" }) -join ' or '
    Get-CimInstance Win32_Process -Filter $filter | ForEach-Object {
        [pscustomobject]@{
            Id = [int]$_.ProcessId; Name = $_.Name
            CpuMs = ($_.KernelModeTime + $_.UserModeTime) / 1e4; PrivateMB = $_.PrivatePageCount / 1MB
        }
    }
}

$process = $null
try {
    Get-ChildItem $build -Exclude publish | Copy-Item -Destination $app -Recurse
    New-Item (Join-Path $app 'portable.flag') -ItemType File | Out-Null
    $data = Join-Path $env:LOCALAPPDATA 'WinMon'
    foreach ($name in 'usage-history.json', 'usage-rolling.json.gz', 'resource-trends.json.gz') {
        $source = Join-Path $data $name
        if (Test-Path $source) { Copy-Item $source $app }
    }
    $settingsPath = Join-Path $data 'settings.json'
    if (Test-Path $settingsPath) {
        $settings = Get-Content $settingsPath -Raw | ConvertFrom-Json
        # Update checks and automatic captures would add one-off work to the measurement.
        $settings | Add-Member AutomaticallyCheckForUpdates $false -Force
        if ($settings.AutoCapture) { $settings.AutoCapture | Add-Member Enabled $false -Force }
        $settings | ConvertTo-Json -Depth 20 | Set-Content (Join-Path $app 'settings.json')
    }

    $process = Start-Process (Join-Path $app 'WinMon.exe') -PassThru
    Write-Host "Build written $((Get-Item (Join-Path $build 'WinMon.dll')).LastWriteTime)."
    Write-Host "WinMon is process $($process.Id). Measuring starts in $WarmupSeconds s and takes $MeasureSeconds s."
    if ($process.WaitForExit($WarmupSeconds * 1000)) { throw 'WinMon exited during warm-up.' }

    $ids = @($process.Id) + @(Get-CimInstance Win32_Process -Filter "Name like 'WinMon.%Service.exe'" |
        ForEach-Object { [int]$_.ProcessId })
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $readings = @(, @(Get-Reading $ids))
    while ($clock.Elapsed.TotalSeconds -lt $MeasureSeconds) {
        if ($process.WaitForExit(5000)) { throw 'WinMon exited during the measurement.' }
        $seconds = $clock.Elapsed.TotalSeconds
        $readings += , @(Get-Reading $ids)
    }

    $results = foreach ($first in $readings[0]) {
        $all = @($readings | ForEach-Object { $_ | Where-Object Id -eq $first.Id })
        if ($all.Count -ne $readings.Count) { throw "$($first.Name) exited during the measurement." }
        $private = $all | Measure-Object PrivateMB -Average -Maximum
        [pscustomobject]@{
            Name = $first.Name
            CpuMsPerSecond = [math]::Round(($all[-1].CpuMs - $first.CpuMs) / $seconds, 1)
            PrivateMBAverage = [math]::Round($private.Average, 1)
            PrivateMBMax = [math]::Round($private.Maximum, 1)
        }
    }

    if ($Trace) {
        $id = $process.Id
        $span = '00:00:00:{0:00}' -f [math]::Min(59, $MeasureSeconds)
        # The heap dump goes last because it forces a full collection.
        $captures = @(
            , @('dotnet-counters', 'collect', '-p', $id, '--counters', 'System.Runtime', '--duration', '00:00:00:15',
                '-o', "$run/counters.csv")
            , @('dotnet-trace', 'collect', '-p', $id, '--profile', 'dotnet-sampled-thread-time', '--duration', $span,
                '-o', "$run/cpu.nettrace")
            , @('dotnet-trace', 'collect', '-p', $id, '--profile', 'gc-verbose', '--duration', $span,
                '-o', "$run/alloc.nettrace")
            , @('dotnet-gcdump', 'collect', '-p', $id, '-t', '180', '-o', "$run/heap.gcdump")
        )
        foreach ($capture in $captures) {
            $tool, $toolArgs = $capture
            & $tool @toolArgs | Out-File "$run/captures.log" -Append
            # One failed capture must not lose the others or the measurement.
            if ($LASTEXITCODE -ne 0) { Write-Warning "$tool failed for $($toolArgs[-1]); see captures.log." }
        }
        $after = (Get-Reading $id).PrivateMB
        Write-Host ('Private memory after the heap dump''s full collection: {0:N1} MB' -f $after)
    }
}
finally {
    if ($process -and !$process.HasExited) {
        # A normal close lets WinMon unsubscribe from its services.
        $null = $process.CloseMainWindow()
        if (!$process.WaitForExit(30000)) { $process.Kill(); $process.WaitForExit() }
    }
    # The copy holds personal history and about 200 MB of binaries.
    Remove-Item $app -Recurse -Force -ErrorAction Continue
}

$results | ConvertTo-Json -AsArray | Set-Content (Join-Path $run 'summary.json')
$baselinePath = Join-Path $root "artifacts/perf/baseline-$WarmupSeconds-$MeasureSeconds.json"
if (!(Test-Path $baselinePath)) {
    Copy-Item (Join-Path $run 'summary.json') $baselinePath
    Write-Host "Saved this run as the baseline: $baselinePath"
}
$baseline = Get-Content $baselinePath -Raw | ConvertFrom-Json
$limit = 1 + $TolerancePercent / 100
$results | ForEach-Object {
    $old = $baseline | Where-Object Name -eq $_.Name
    $high = $old -and ($_.CpuMsPerSecond -gt $old.CpuMsPerSecond * $limit -or
        $_.PrivateMBAverage -gt $old.PrivateMBAverage * $limit)
    [pscustomobject]@{
        Name = $_.Name; 'CPU ms/s' = $_.CpuMsPerSecond; 'CPU baseline' = $old.CpuMsPerSecond
        'Private MB' = $_.PrivateMBAverage; 'Private baseline' = $old.PrivateMBAverage
        Result = if (!$old) { 'NEW' } elseif ($high) { 'HIGH' } else { 'OK' }
    }
} | Format-Table -AutoSize
Write-Host "Summary: $(Join-Path $run 'summary.json')"
