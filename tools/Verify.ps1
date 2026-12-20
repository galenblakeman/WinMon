#requires -Version 7.4
<#
.SYNOPSIS
Build and test WinMon and report the result and elapsed time for each step.

.DESCRIPTION
Builds into artifacts/verify/build (or build-store with -Store), so normal bin folders are left alone. Each smoke
mode writes to artifacts/verify/<timestamp>-<variant>/<mode>. Use -TestProject with a test project name
such as MonCore.Tests to build and test that project and its dependencies. Exits 1 if any step failed.

.EXAMPLE
./tools/Verify.ps1 -Smoke feature, services
#>
[CmdletBinding()]
param(
    [ValidateSet('all', 'full', 'feature', 'pop-out', 'snapshot', 'search', 'compact', 'services', 'usage', 'connections', 'capture', 'chart', 'gauges', 'stress', 'network-speed', 'memory-speed', 'disk-speed')]
    [string[]]$Smoke = @(),
    [switch]$Store,
    [switch]$SkipTests,
    [ValidateSet('All', 'Unit', 'Integration')]
    [string]$TestScope = 'All',
    [string]$TestFilter,
    [ValidateNotNullOrWhiteSpace()]
    [string]$TestProject
)
$ErrorActionPreference = 'Stop'
$totalTimer = [Diagnostics.Stopwatch]::StartNew()
$root = Split-Path $PSScriptRoot -Parent
. (Join-Path $PSScriptRoot 'TestResults.ps1')
$modes = [ordered]@{
    full = '--smoke-output'
    feature = '--feature-smoke-output'
    'pop-out' = '--pop-out-smoke-output'
    snapshot = '--snapshot-smoke-output'
    search = '--search-smoke-output'
    compact = '--compact-smoke-output'
    services = '--services-smoke-output'
    usage = '--usage-smoke-output'
    connections = '--connections-smoke-output'
    capture = '--capture-smoke-output'
    chart = '--chart-smoke-output'
    gauges = '--gauges-smoke-output'
    stress = '--stress-smoke-output'
    'network-speed' = '--network-speed-smoke-output'
    'memory-speed' = '--memory-speed-smoke-output'
    'disk-speed' = '--disk-speed-smoke-output'
}
$Smoke = @(if ($Smoke -contains 'all') { $modes.Keys } else { $Smoke | Select-Object -Unique })
$build = Join-Path $root "artifacts/verify/$(if ($Store) { 'build-store' } else { 'build' })"
$variant = if ($Store) { 'store' } else { 'desktop' }
$timestamp = Get-Date -Format 'yyyyMMdd-HHmmss-fff'
$run = Join-Path $root "artifacts/verify/$timestamp-$variant"
$testResults = Join-Path $run 'tests'
$options = @('-c', 'Release', '-m:1', '-p:UseSharedCompilation=false', '--artifacts-path', $build)
if ($Store) { $options += '-p:StoreBuild=true' }
$scopeFilter = switch ($TestScope) {
    'Unit' { 'TestCategory!=Integration&TestCategory!=Elevated' }
    'Integration' { 'TestCategory=Integration' }
    default { $null }
}
$effectiveTestFilter = if ($scopeFilter -and $TestFilter) { "($scopeFilter)&($TestFilter)" }
    elseif ($scopeFilter) { $scopeFilter }
    else { $TestFilter }
$results = [Collections.Generic.List[object]]::new()

function Add-Result([string]$Step, [bool]$Passed, [timespan]$Elapsed, [string]$Detail) {
    $results.Add([pscustomobject]@{ Step = $Step; Passed = $Passed; Detail = $Detail })
    Write-Host "$(if ($Passed) { 'PASS' } else { 'FAIL' }) $Step$(if ($Detail) { ": $Detail" }) [$($Elapsed.ToString('hh\:mm\:ss\.fff'))]" -ForegroundColor ($Passed ? 'Green' : 'Red')
}

Push-Location $root
try {
    & (Join-Path $PSScriptRoot 'Test-Verification.ps1')
    $projects = @(Get-VerificationProjects $root)
    if ($TestProject) {
        $selected = @($projects | Where-Object BaseName -eq $TestProject)
        if ($selected.Count -ne 1) {
            throw "Test project '$TestProject' did not match exactly one project. Available projects: $($projects.BaseName -join ', ')"
        }
        $projects = $selected
    }

    $stepTimer = [Diagnostics.Stopwatch]::StartNew()
    $buildTarget = if ($TestProject) { $projects[0].FullName } else { 'WinMon.sln' }
    $buildStep = if ($TestProject) { "build $($projects[0].BaseName)" } else { 'build' }
    dotnet build $buildTarget @options -v quiet
    Add-Result $buildStep ($LASTEXITCODE -eq 0) $stepTimer.Elapsed $(if ($Store) { 'Store variant' })
    if (!$TestProject) {
        # The benchmark is outside the solution; building it catches renamed internal members it uses.
        $stepTimer.Restart()
        dotnet build tools/WinMon.Performance/WinMon.Performance.csproj @options -v quiet
        Add-Result 'build benchmark' ($LASTEXITCODE -eq 0) $stepTimer.Elapsed
    }
    elseif ($Smoke.Count -gt 0 -and $LASTEXITCODE -eq 0) {
        $stepTimer.Restart()
        dotnet build src/WinMon/WinMon.csproj @options -v quiet
        Add-Result 'build WinMon for smoke' ($LASTEXITCODE -eq 0) $stepTimer.Elapsed
    }
    if ($results.Where({ !$_.Passed }).Count -eq 0) {
        if (!$SkipTests) {
            $testsTimer = [Diagnostics.Stopwatch]::StartNew()
            $executed = 0
            foreach ($projectFile in $projects) {
                $stepTimer.Restart()
                $project = $projectFile.BaseName
                $testOptions = @($options + '--no-build' + '--logger' + "trx;LogFileName=$project.trx" + '--results-directory' + $testResults)
                if ($effectiveTestFilter) { $testOptions += @('--filter', $effectiveTestFilter) }
                $testOptions += @('--', 'NUnit.ExplicitMode=None')
                dotnet test $projectFile.FullName @testOptions
                $testExitCode = $LASTEXITCODE
                $summary = Get-TestSummary (Join-Path $testResults "$project.trx") ([bool]$Store)
                $executed += $summary.Executed
                $allowEmpty = $TestScope -eq 'Integration' -or $TestFilter
                $detail = @($summary.Detail, $effectiveTestFilter).Where({ $_ }) -join '; '
                Add-Result "$project tests" ($testExitCode -eq 0 -and $null -ne $summary -and $summary.Passed -and
                    ($allowEmpty -or $summary.Executed -gt 0)) $stepTimer.Elapsed $detail
            }
            Add-Result 'test selection' ($executed -gt 0) $testsTimer.Elapsed "$executed tests executed"
        }

        $exe = Join-Path $build 'bin/WinMon/release_win-x64/WinMon.exe'
        foreach ($name in $Smoke) {
            $stepTimer.Restart()
            $output = Join-Path $run $name
            Write-Host "Running $name smoke..."
            $process = Start-Process -FilePath $exe -ArgumentList $modes[$name], "`"$output`"" -PassThru
            # Reading Handle keeps it open, so ExitCode is still available after the process exits.
            $null = $process.Handle
            # Modes stop themselves after at most 90 seconds; this only catches a hang.
            if (!$process.WaitForExit(120000)) {
                $process.Kill()
                Add-Result "$name smoke" $false $stepTimer.Elapsed "did not exit within 120 s; output in $output"
                continue
            }

            $failure = Join-Path $output 'failure.txt'
            if ($process.ExitCode -eq 0) {
                $renders = @(Get-ChildItem -LiteralPath $output -Filter *.png -ErrorAction SilentlyContinue).Count
                Add-Result "$name smoke" $true $stepTimer.Elapsed "$renders renders in $output"
            }
            elseif (Test-Path -LiteralPath $failure) {
                Add-Result "$name smoke" $false $stepTimer.Elapsed "exit $($process.ExitCode); $failure"
                Get-Content -LiteralPath $failure -TotalCount 5 | ForEach-Object { Write-Host "    $_" }
            }
            else {
                Add-Result "$name smoke" $false $stepTimer.Elapsed "exit $($process.ExitCode) without failure.txt; output in $output"
            }
        }
    }
}
finally {
    Pop-Location
}

$failed = $results.Where({ !$_.Passed }).Count
Write-Host ''
Write-Host "$($results.Count - $failed) passed, $failed failed [$($totalTimer.Elapsed.ToString('hh\:mm\:ss\.fff')) total]" -ForegroundColor ($failed ? 'Red' : 'Green')
exit ($failed ? 1 : 0)
