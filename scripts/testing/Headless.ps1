function New-HeadlessDataDirectory([string] $Parent, [string] $Run) {
    # The report directory already uses the run name and may have the same parent.
    $private = Join-Path $Parent "data-$Run"
    if (Test-Path -LiteralPath $private) { throw 'A private scratch directory is required.' }
    [IO.Directory]::CreateDirectory($private).FullName
}

function Set-TestBrowser($Context, [string] $Requested) {
    $Context.Browser = $null
    $Context.BrowserVersion = $null
    $candidates = if ($Requested) { $Requested } else {
        foreach ($folder in [Environment]::GetFolderPath('ProgramFilesX86'), [Environment]::GetFolderPath('ProgramFiles')) {
            if (!$folder) { continue }
            Join-Path $folder 'Microsoft/Edge/Application/msedge.exe'
            Join-Path $folder 'Google/Chrome/Application/chrome.exe'
        }
    }
    foreach ($candidate in $candidates) {
        if ([IO.Path]::GetFileName($candidate) -in 'msedge.exe','chrome.exe','chromium.exe' -and
            [IO.File]::Exists($candidate)) {
            $Context.Browser = $candidate
            # A browser update can replace or remove the executable before the report is written.
            try { $Context.BrowserVersion = [Diagnostics.FileVersionInfo]::GetVersionInfo($candidate).FileVersion }
            catch { $Context.BrowserVersion = 'Unavailable' }
            return
        }
    }
    if ($Requested) {
        New-TestFinding 'Configured browser' 'Failed' 'Check -BrowserPath. Expected an existing msedge.exe, chrome.exe or chromium.exe.'
    }
}

function Read-TestRun([string] $Path, [string] $Suite) {
    $document = [xml][IO.File]::ReadAllText($Path)
    $results = $document.SelectNodes("//*[local-name()='UnitTestResult']")
    if (!$results.Count) { throw 'Test run produced no results.' }
    $index = 0
    foreach ($result in $results) {
        $index++
        # Theory arguments, machine names, stack traces and local paths stay out of the public summary.
        $name = ($result.GetAttribute('testName') -split '\(', 2)[0] + " [$index]"
        $status = switch ($result.GetAttribute('outcome')) {
            'Passed' { 'Passed' }
            'NotExecuted' { 'Skipped' }
            default { 'Failed' }
        }
        $time = [TimeSpan]::Zero
        $null = [TimeSpan]::TryParse($result.GetAttribute('duration'), [ref]$time)
        $reason = ''
        if ($status -ne 'Passed') {
            $errorNode = $result.SelectSingleNode(".//*[local-name()='Message' or local-name()='StdOut']")
            if ($errorNode) {
                # An unquoted Windows path can contain spaces. Keep only the diagnostic prefix.
                $reason = ($errorNode.InnerText.Trim() -split '[\r\n]')[0] -replace '(?i)["'']?(https?://|[a-z]:[\\/]|\\\\).*', '[redacted]'
                $reason = $reason -replace '(?i)(token|authorization|secret|password)[ :=]+.*', '[redacted]'
                if ($status -eq 'Skipped' -and $reason -like 'Set DESKTOP_MANAGER_WALLPAPER_HEADLESS_CHROMIUM*') {
                    $reason = 'No headless browser was available. Rerun Test.ps1 with -BrowserPath pointing to Edge or Chrome.'
                }
                if ($reason.Length -gt 180) { $reason = $reason.Substring(0, 180) }
            }
            if (!$reason) { $reason = "$Suite recorded $($result.GetAttribute('outcome'))." }
        }
        New-TestFinding $name $status $reason $time.TotalMilliseconds
    }
}

function Get-ToolFailure($Tool) {
    $text = $Tool.Text + ' ' + $Tool.Error
    $codes = [regex]::Matches($text, '\b(?:MSB|NU|CS|NETSDK|WMC|XAML)\d{4,5}\b') | ForEach-Object Value | Sort-Object -Unique
    return ("dotnet exited with code $($Tool.Code). " + ($codes -join ', ')).Trim()
}

function Test-ManagerPlatform([string] $Executable, [string] $Platform) {
    $stream = [IO.File]::OpenRead($Executable)
    try {
        $machine = [Reflection.PortableExecutable.PEHeaders]::new($stream).CoffHeader.Machine
        return ($Platform -eq 'x64' -and $machine -eq 'Amd64') -or ($Platform -eq 'ARM64' -and $machine -eq 'Arm64')
    } catch [BadImageFormatException] { return $false }
    finally { $stream.Dispose() }
}

function Test-PreparedManager([string] $Directory, [string] $Stamp, [string] $Platform) {
    foreach ($component in 'App.exe','App.dll','Application.dll','Core.dll','Windows.dll') {
        $file = Join-Path $Directory ('ChatGPTDesktopManager.' + $component)
        if (![IO.File]::Exists($file) -or [Diagnostics.FileVersionInfo]::GetVersionInfo($file).ProductVersion -cne $Stamp) {
            return $false
        }
    }
    if (!(Test-ManagerPlatform (Join-Path $Directory 'ChatGPTDesktopManager.App.exe') $Platform)) { return $false }
    foreach ($name in 'ChatGPTDesktopManager.App.pri','Microsoft.UI.Xaml.dll','coreclr.dll') {
        if (![IO.File]::Exists((Join-Path $Directory $name))) { return $false }
    }
    foreach ($name in 'private-visual-host.marker','WindowProbe.dll','test-data','bak') {
        if (Test-Path -LiteralPath (Join-Path $Directory $name)) { return $false }
    }
    return !(Get-ChildItem -LiteralPath $Directory -File -Filter 'ChatGPTDesktopManager.*.pdb')
}

function Invoke-PrepareManager($Context) {
    $destination = Join-Path $Context.Output 'manager'
    $staging = Join-Path $Context.Scratch 'publish'
    $changed = 'Source or test suite changed. Rerun before preparing the dedicated manager.'
    if (!(Test-CurrentRevision $Context)) {
        New-TestFinding 'Prepare dedicated manager' 'Failed' $changed
        return
    }
    $revision = $Context.Revision
    $stamp = "$($revision.Version)+test.$($revision.Source).$($revision.Commit)"
    # Never inherit symbols or private test host outputs from a previous build.
    $publish = Invoke-TestTool $Context @('publish', 'src/ChatGPTDesktopManager.App/ChatGPTDesktopManager.App.csproj',
        '-c', 'Release', "-p:Platform=$($Context.Platform)", '--artifacts-path', (Join-Path $Context.Scratch 'm'),
        '--nologo', '-v:q', '--self-contained', '-p:IncludeSourceRevisionInInformationalVersion=false',
        "-p:InformationalVersion=$stamp", '-p:DebugType=none', '-p:CopyOutputSymbolsToPublishDirectory=false', '-o', $staging)
    if ($publish.Code) {
        New-TestFinding 'Prepare dedicated manager' 'Failed' (Get-ToolFailure $publish)
    } elseif (!(Test-CurrentRevision $Context)) {
        New-TestFinding 'Prepare dedicated manager' 'Failed' $changed
    } elseif (!(Test-PreparedManager $staging $stamp $Context.Platform)) {
        New-TestFinding 'Prepare dedicated manager' 'Failed' 'Check the build architecture, files, version stamps and unexpected test data or symbols.'
    } elseif (Test-Path -LiteralPath $destination) {
        New-TestFinding 'Prepare dedicated manager' 'Failed' 'The output directory already exists.'
    } else {
        Copy-Item -LiteralPath $staging -Destination $destination -Recurse -ErrorAction Stop
        New-TestFinding 'Prepare dedicated manager' 'Passed' '' 0 @{ Directory = 'manager'; Started = $false }
    }
}

function Invoke-RunnerContracts([scriptblock] $Checks) {
    $count = 0
    try {
        & $Checks | ForEach-Object {
            if (!$_.Name -or $_.Outcome -notin 'Passed','Failed','Skipped','NotRun' -or
                ($_.Outcome -ne 'Passed' -and !$_.Reason)) {
                throw 'Unexpected safety check output.'
            }
            $count++
            $_
        }
        if (!$count) { New-TestFinding 'Runner safety contracts' 'Failed' 'No safety check results were produced.' }
    } catch {
        # Assertion names are fixed labels. Other exception messages can contain local paths.
        $label = $_.Exception.Data['ContractName']
        $source = [IO.Path]::GetFileName($_.InvocationInfo.ScriptName)
        $reason = if ($label) { "Failed assertion. $label" }
            elseif ($source) { "$source line $($_.InvocationInfo.ScriptLineNumber)" }
            else { 'Safety check execution failed.' }
        New-TestFinding 'Runner safety contracts' 'Failed' $reason
    }
}

function Invoke-HeadlessChecks($Context) {
    $common = @('-c', 'Release', "-p:Platform=$($Context.Platform)", '--artifacts-path', $Context.Build, '--nologo', '-v:q')
    $tests = @(Get-ChildItem -LiteralPath (Join-Path $Context.Root 'tests') -Directory -Filter '*.Tests' | Sort-Object Name)
    if (!$tests.Count) { throw 'No test projects detected.' }
    $build = Invoke-TestTool $Context (@('build', 'src/ChatGPTDesktopManager.sln') + $common)
    if ($build.Code) {
        New-TestFinding 'Build solution' 'Failed' (Get-ToolFailure $build)
        foreach ($suite in $tests) { New-TestFinding $suite.Name 'NotRun' 'Solution build failed.' }
    } else {
        foreach ($suite in $tests) {
            $project = Join-Path $suite.FullName ($suite.Name + '.csproj')
            $trx = $suite.Name + '.trx'
            $path = Join-Path $Context.Scratch $trx
            $options = @('--no-build', '--results-directory', $Context.Scratch, '--logger', "trx;LogFileName=$trx",
                '--filter', 'FullyQualifiedName!~Imported_wallpaper_appears_through_the_page_surface_and_can_be_removed&FullyQualifiedName!~RejectsActualWildcardListenerOnAnIsolatedRunner')
            try {
                $tool = Invoke-TestTool $Context (@('test', $project) + $common + $options)
                if (![IO.File]::Exists($path)) {
                    New-TestFinding $suite.Name 'Failed' ("No test results produced. " + (Get-ToolFailure $tool))
                    continue
                }
                $cases = @(Read-TestRun $path $suite.Name)
                $cases
                if ($tool.Code -and !($cases | Where-Object Outcome -eq 'Failed')) {
                    New-TestFinding $suite.Name 'Failed' (Get-ToolFailure $tool)
                }
            }
            catch {
                New-TestFinding $suite.Name 'Failed' ("Test execution or TRX parsing failed. " + $_.Exception.GetType().Name)
            }
        }
    }

    # Run orchestration contracts with synthetic targets. No desktop provider or acceptance script runs here.
    Invoke-RunnerContracts { & (Join-Path $Context.Root 'tests/runner/Test-Runner.ps1') }

    if ($Context.PrepareTestBuild) { Invoke-PrepareManager $Context }
}
