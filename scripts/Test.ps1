#requires -Version 7.4
[CmdletBinding()]
param(
    [ValidateSet('Headless', 'Headed', 'All')] [string] $Mode = 'Headless',
    [ValidateSet('x64', 'ARM64')] [string] $Platform = $(if ([Runtime.InteropServices.RuntimeInformation]::ProcessArchitecture -eq 'Arm64') { 'ARM64' } else { 'x64' }),
    [string] $ReportDirectory = (Join-Path $PSScriptRoot '../artifacts/tests'),
    [string] $TestDataDirectory,
    [string] $BrowserPath,
    [string] $BaselineDirectory,
    [switch] $PrepareTestBuild,
    [switch] $IsolatedVisual,
    [switch] $InstalledChatGpt,
    [ValidateRange(1, 3600)] [int] $VisualIdleSeconds = 5,
    [int] $ManagerPid,
    [long] $ManagerHwnd,
    [string] $ManagerPath,
    [Nullable[DateTimeOffset]] $ManagerStarted,
    [int] $ChatGptPid,
    [long] $ChatGptHwnd,
    [string] $ChatGptPath,
    [Nullable[DateTimeOffset]] $ChatGptStarted,
    [switch] $DedicatedTestWindows,
    [string] $BindingPath,
    [switch] $SaveBinding,
    [switch] $ManagerScroll,
    [switch] $SyntheticChatScroll,
    [ValidateRange(1, 30)] [int] $SampleSeconds = 2
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/testing/Common.ps1"
. "$PSScriptRoot/testing/Headless.ps1"
. "$PSScriptRoot/testing/Headed.ps1"
. "$PSScriptRoot/testing/Report.ps1"

function Resolve-TestPath([string] $Path) {
    if ($Path) { [IO.Path]::GetFullPath($Path, $PWD.ProviderPath) }
}

$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$run = 'run-' + [DateTime]::UtcNow.ToString('yyyyMMdd-HHmmss') + '-' + [Guid]::NewGuid().ToString('N').Substring(0, 8)
$output = Join-Path (Resolve-TestPath $ReportDirectory) $run
$null = [IO.Directory]::CreateDirectory($output)
$work = [IO.Directory]::CreateTempSubdirectory('cdm-')
$owned = @($work.FullName)
$exitCode = 1
$start = [DateTimeOffset]::UtcNow
try {
    $data = Resolve-TestPath $TestDataDirectory
    $context = @{
        Root = $root; Output = $output; Scratch = $work.FullName; Build = (Join-Path $work.FullName 'b')
        Revision = Get-TestRevision $root; Controls = @(Get-ControlInventory $root)
        Browser = $null; BrowserVersion = $null; Platform = $Platform; TempData = $null
        PrepareTestBuild = $PrepareTestBuild.IsPresent
        IsolatedVisual = $IsolatedVisual.IsPresent
        InstalledChatGpt = $InstalledChatGpt.IsPresent
        VisualIdleSeconds = $VisualIdleSeconds
        Baseline = Resolve-TestPath $BaselineDirectory
        Windows = @{
            ManagerPid = $ManagerPid; ManagerHwnd = $ManagerHwnd; ManagerPath = Resolve-TestPath $ManagerPath
            ManagerStarted = $ManagerStarted; ChatGptPid = $ChatGptPid; ChatGptHwnd = $ChatGptHwnd
            ChatGptPath = Resolve-TestPath $ChatGptPath; ChatGptStarted = $ChatGptStarted
            Dedicated = $DedicatedTestWindows.IsPresent; DataDirectory = $data; SampleSeconds = $SampleSeconds
            BindingPath = Resolve-TestPath $BindingPath; SaveBinding = $SaveBinding.IsPresent
            ManagerScroll = $ManagerScroll.IsPresent; SyntheticChatScroll = $SyntheticChatScroll.IsPresent
        }
    }
    $phases = foreach ($phase in Get-TestPhases $Mode) {
        $timer = [Diagnostics.Stopwatch]::StartNew()
        Write-Host "Running $phase checks."
        $items = @(
            try {
                if ($phase -eq 'Headless') {
                    Set-TestBrowser $context (Resolve-TestPath $BrowserPath)
                    # All reserves the specified data directory for identity checks only.
                    if ($Mode -eq 'Headless' -and $data) {
                        $context.TempData = New-HeadlessDataDirectory $data $run
                        $owned += $context.TempData
                    }
                    Invoke-HeadlessChecks $context
                } else {
                    Invoke-HeadedChecks $context
                    if ($IsolatedVisual -or $InstalledChatGpt) { Invoke-VisualChecks $context }
                }
                $now = Get-TestRevision $root
                $stability = @()
                if ($now.Source -ne $context.Revision.Source -or $now.Commit -ne $context.Revision.Commit) {
                    $stability += New-TestFinding 'Source stability' 'Failed' 'Source changed during the run. Rebuild and rerun.'
                }
                if ($now.Harness -ne $context.Revision.Harness) {
                    $stability += New-TestFinding 'Test suite stability' 'Failed' 'Tests or runner changed during the run. Repeat with one test suite.'
                }
                $stability
                if ($phase -eq 'Headless' -and $context.Baseline) {
                    Compare-WallpaperTiming $context $stability
                }
            } catch {
                $where = [IO.Path]::GetFileName($_.InvocationInfo.ScriptName) + ' line ' + $_.InvocationInfo.ScriptLineNumber
                New-TestFinding "$phase runner" 'Failed' ("$where. " + $_.Exception.GetType().Name)
            }
        )
        if (!$items.Count) { $items = @(New-TestFinding $phase 'Failed' 'Empty test run.') }
        [pscustomobject]@{ Mode = $phase; Summary = Get-TestSummary $items
            Seconds = [Math]::Round($timer.Elapsed.TotalSeconds, 2); Tests = $items }
    }
    $exitCode = Write-TestReport $context $Mode @($phases) $start
    Write-Host "Report saved to $output\report.md"
}
finally {
    foreach ($directory in $owned) {
        if (![IO.Directory]::Exists($directory)) { continue }
        $resolved = (Resolve-Path -LiteralPath $directory).ProviderPath
        if ($resolved -ne $directory -or [IO.File]::GetAttributes($resolved).HasFlag([IO.FileAttributes]::ReparsePoint)) { continue }
        $isTemp = [IO.Path]::GetDirectoryName($resolved) -eq [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetTempPath()) -and
            [IO.Path]::GetFileName($resolved).StartsWith('cdm-')
        $isData = $data -and $resolved -eq (Join-Path $data "data-$run")
        if ($isTemp -or $isData) {
            Remove-Item -LiteralPath $resolved -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
}
exit $exitCode
