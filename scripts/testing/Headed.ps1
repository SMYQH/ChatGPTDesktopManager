$WindowChecks = 'Window binding', 'Process samples', 'Manager UI Automation', 'ChatGPT UI Automation',
    'Warning layout', 'Manager scroll and background paint', 'Synthetic ChatGPT scroll and background paint'

function Get-UnavailableWindows([string] $Reason) {
    foreach ($check in $WindowChecks) { New-TestFinding $check 'NotRun' $Reason }
}

function Test-SavedPair($Pair) {
    try {
        if ($Pair.Dedicated -isnot [bool] -or !$Pair.Dedicated -or
            ![IO.Path]::IsPathFullyQualified([string]$Pair.DataDirectory) -or
            [guid]$Pair.Desktop -eq [guid]::Empty -or $Pair.Source -notmatch '^[0-9a-f]{64}$' -or
            $Pair.Manager.Pid -eq $Pair.ChatGpt.Pid -or $Pair.Manager.Hwnd -eq $Pair.ChatGpt.Hwnd) { return $false }
        foreach ($target in $Pair.Manager,$Pair.ChatGpt) {
            if ([int]$target.Pid -le 0 -or [long]$target.Hwnd -le 0 -or
                ![IO.Path]::IsPathFullyQualified([string]$target.Path) -or !$target.Started -or
                [DateTimeOffset]$target.Started -eq [DateTimeOffset]::MinValue -or
                $target.ImageHash -notmatch '^[0-9a-f]{64}$' -or [string]::IsNullOrWhiteSpace($target.Version)) { return $false }
        }
        return $true
    } catch { return $false }
}

function Get-WindowRequest($Context) {
    $options = $Context.Windows
    $reuse = !!$options.BindingPath -and !$options.SaveBinding
    if ($reuse) {
        if ($options.ManagerPid -or $options.ManagerHwnd -or $options.ChatGptPid -or $options.ChatGptHwnd -or
            $options.ManagerPath -or $options.ChatGptPath -or $options.ManagerStarted -or $options.ChatGptStarted) {
            throw 'Specify an existing binding or a new pair, never override a saved target.'
        }
        $file = [IO.FileInfo]::new($options.BindingPath)
        if (!$file.Exists -or $file.Length -gt 32768 -or $file.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) {
            throw 'Missing or invalid binding file. Supply dedicated test windows.'
        }
        try {
            $windows = [IO.File]::ReadAllText($file.FullName) | ConvertFrom-Json -AsHashtable
            if (!(Test-SavedPair $windows)) { throw 'Incomplete binding.' }
            if ($options.DataDirectory -and $windows.DataDirectory -ne $options.DataDirectory) { throw 'Data directory mismatch.' }
        } catch { throw 'Invalid binding or data directory mismatch. Rebind the test pair.' }
        if ($windows.Source -cne $Context.Revision.Source) {
            throw 'Source changed. Rebuild and restart only the dedicated manager, then rebind.'
        }
    } else {
        if (!$options.Dedicated -or !$options.DataDirectory -or $options.ManagerPid -le 0 -or $options.ManagerHwnd -le 0 -or
            $options.ChatGptPid -le 0 -or $options.ChatGptHwnd -le 0) {
            throw 'Missing designated background pair. Specify dedicated PIDs, HWNDs and data directory or a saved binding.'
        }
        if ($options.SaveBinding -and (!$options.BindingPath -or (Test-Path -LiteralPath $options.BindingPath))) {
            throw 'Saving a binding requires a new file. An existing binding will never be replaced.'
        }
        $windows = @{
            Manager = @{ Pid = $options.ManagerPid; Hwnd = $options.ManagerHwnd
                Path = $options.ManagerPath; Started = $options.ManagerStarted }
            ChatGpt = @{ Pid = $options.ChatGptPid; Hwnd = $options.ChatGptHwnd
                Path = $options.ChatGptPath; Started = $options.ChatGptStarted }
            DataDirectory = $options.DataDirectory; Dedicated = $true
        }
    }
    @{
        Windows = $windows; Reuse = $reuse; Source = $Context.Revision.Source; Commit = $Context.Revision.Commit
        Modified = $Context.Revision.Modified; Version = $Context.Revision.Version; Platform = $Context.Platform
        ControlIds = @($Context.Controls.Id); ManagerScroll = $options.ManagerScroll
        SyntheticChatScroll = $options.SyntheticChatScroll; SampleSeconds = $options.SampleSeconds
    }
}

function Invoke-HeadedChecks($Context) {
    try { $request = Get-WindowRequest $Context }
    catch {
        Get-UnavailableWindows $_.Exception.Message
        return
    }
    $helper = Join-Path $Context.Build 'bin/WindowProbe/release/WindowProbe.dll'
    if (![IO.File]::Exists($helper)) {
        $build = Invoke-TestTool $Context @('build','scripts/testing/WindowProbe/WindowProbe.csproj','-c','Release',
            "-p:Platform=$($Context.Platform)", '--artifacts-path', $Context.Build, '--nologo', '-v:q')
        if ($build.Code -or ![IO.File]::Exists($helper)) {
            New-TestFinding 'Build background probe' 'Failed' (Get-ToolFailure $build)
            Get-UnavailableWindows 'The background probe could not be built.'
            return
        }
    }
    # The previous phase or the probe build can take minutes. Recheck before any window access.
    if (!(Test-CurrentRevision $Context)) {
        Get-UnavailableWindows 'Source or test suite changed. Rerun before accessing the designated windows.'
        return
    }
    try {
        $tool = Invoke-TestTool $Context @($helper) ($request | ConvertTo-Json -Depth 8 -Compress) (60 + $request.SampleSeconds)
    }
    catch [TimeoutException] {
        if ($request.ManagerScroll -or $request.SyntheticChatScroll) {
            New-TestFinding 'Restore scroll position' 'Failed' 'Probe timeout. Scroll restoration unconfirmed on the dedicated window.'
        }
        Get-UnavailableWindows 'The background provider timed out. No foreground fallback.'
        return
    }
    try {
        $response = $tool.Text | ConvertFrom-Json -AsHashtable
        if ($tool.Code -notin 0,2 -or $response.Results.Count -ne $WindowChecks.Count) { throw 'Incomplete probe.' }
        for ($index = 0; $index -lt $WindowChecks.Count; $index++) {
            $entry = $response.Results[$index]
            if ($entry.Name -cne $WindowChecks[$index] -or $entry.Outcome -cnotin 'Passed','Failed','Skipped','NotRun' -or
                ($entry.Outcome -eq 'Passed' -and ($tool.Code -or $null -eq $entry.Data)) -or
                ($entry.Outcome -ne 'Passed' -and !$entry.Reason)) { throw 'Invalid probe finding.' }
        }
        if (!$tool.Code -and ($response.Results[0].Outcome -ne 'Passed' -or !(Test-SavedPair $response.Binding) -or
            $response.Binding.Source -cne $request.Source)) { throw 'Invalid probe binding.' }
    } catch {
        New-TestFinding 'Background probe' 'Failed' 'Window provider could not produce a valid result.'
        Get-UnavailableWindows 'Probe failure.'
        return
    }
    foreach ($entry in $response.Results) {
        New-TestFinding $entry.Name $entry.Outcome $entry.Reason 0 $entry.Data
        if ($entry.Name -eq 'Manager UI Automation' -and $entry.Outcome -eq 'Passed') {
            foreach ($observed in $entry.Data.Controls) {
                foreach ($control in $Context.Controls) {
                    if ($control.Id -ceq $observed.Id) {
                        $control.Result = 'ObservedInLive'
                        $control.Observed = $observed
                    }
                }
            }
        }
    }
    if (!$tool.Code -and $Context.Windows.SaveBinding -and $response.Binding) {
        # Keep ISO timestamps and exact ticks. Bindings never enter the shareable report.
        $original = [Text.Json.JsonDocument]::Parse([string]$tool.Text, [Text.Json.JsonDocumentOptions]::new())
        try { Write-NewTestFile $Context.Windows.BindingPath $original.RootElement.GetProperty('Binding').GetRawText() }
        finally { $original.Dispose() }
    }
}

function Add-FixtureObservations($Context, $Layout) {
    foreach ($control in $Context.Controls) {
        $observations = @($Layout.Controls | Where-Object { $_.Id -ceq $control.Id })
        if (!$observations.Count) { continue }
        $exercised = $control.Id -cin $Layout.Exercised
        $control.Fixture += [ordered]@{ Language = $Layout.Language; Exercised = $exercised; Observations = $observations }
        $control.Result = if ($control.Observed) { 'ObservedInBoth' } else { 'ObservedInFixture' }
    }
}

function Test-VisualLayout($Layout, [string] $Language) {
    if (!$Layout -or $Layout.Language -ne $Language -or !$Layout.Controls.Count -or
        $Layout.Checks.Count -ne 8 -or !$Layout.Pages.Count) { return $false }
    $warnings = @($Layout.Checks | ForEach-Object { "$($_.Status)-$($_.Theme)-$($_.Width)" })
    $pages = @($Layout.Pages | ForEach-Object { "$($_.Section)-$($_.Theme)-$($_.Width)" })
    $maintenance = @($Layout.Controls | Where-Object {
        $_.Id -in 'ReinstallPackage','UninstallPackage' -and $_.LaidOut -is [bool] -and $_.LaidOut
    } | ForEach-Object { "$($_.Stage)-$($_.Id)" })
    foreach ($theme in 'Light','Dark') {
        foreach ($width in 420,680,1160) {
            if ($width -ne 680 -and ("Open-$theme-$width" -notin $warnings -or
                "ClosureUnconfirmed-$theme-$width" -notin $warnings)) { return $false }
            if ("Install-$theme-$width-ReinstallPackage" -notin $maintenance -or
                "Install-$theme-$width-UninstallPackage" -notin $maintenance) { return $false }
            foreach ($section in 'Install','Appearance','Settings','Diagnostics') {
                if ("$section-$theme-$width" -notin $pages) { return $false }
            }
        }
    }
    return $true
}

function Invoke-VisualChecks($Context) {
    $common = @('-c','Release', "-p:Platform=$($Context.Platform)", '--nologo', '-v:q')
    $test = Join-Path $Context.Build 'bin/ChatGPTDesktopManager.Windows.Tests/release/ChatGPTDesktopManager.Windows.Tests.dll'
    $helper = Join-Path $Context.Build 'bin/WindowProbe/release/WindowProbe.dll'
    if (![IO.File]::Exists($test) -or ![IO.File]::Exists($helper)) {
        $build = Invoke-TestTool $Context (@('build','tests/ChatGPTDesktopManager.Windows.Tests/ChatGPTDesktopManager.Windows.Tests.csproj',
            '--artifacts-path', $Context.Build) + $common)
        if ($build.Code) {
            New-TestFinding 'Private visual fixtures' 'Failed' (Get-ToolFailure $build)
            return
        }
    }
    $isolated = Join-Path $Context.Scratch 'v'
    $targets = Join-Path $Context.Root 'tests/visual/VisualHost.targets'
    $build = Invoke-TestTool $Context (@('build','src/ChatGPTDesktopManager.App/ChatGPTDesktopManager.App.csproj',
        '--artifacts-path', $isolated, "-p:CustomAfterMicrosoftCommonTargets=$targets") + $common)
    $manager = Join-Path $isolated "bin/ChatGPTDesktopManager.App/release_win-$($Context.Platform.ToLowerInvariant())/ChatGPTDesktopManager.App.dll"
    $checks = @(
        if ($Context['IsolatedVisual']) { 'webview','en-US','zh-Hans' }
        if ($Context['InstalledChatGpt']) { 'installed-en-US','installed-zh-Hans','installed-webview' }
    )
    $versions = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    foreach ($fixture in $checks) {
        $timer = [Diagnostics.Stopwatch]::StartNew()
        $isWeb = $fixture -in 'webview','installed-webview'
        $installed = $fixture.StartsWith('installed-')
        $case = if ($isWeb -and $installed) { 'Installed ChatGPT styles in private WebView2' }
            elseif ($installed) { "Installed ChatGPT preflight $($fixture.Substring(10))" }
            elseif ($isWeb) { 'Private WebView2 wallpaper' }
            else { "Private WinUI controls and layout $fixture" }
        try {
            $out = [IO.Directory]::CreateDirectory((Join-Path $Context.Output "isolated-$fixture")).FullName
            if (!$isWeb -and $build.Code) {
                New-TestFinding $case 'Failed' (Get-ToolFailure $build)
                continue
            }
            $file = if ($isWeb) { $test } else { $manager }
            if (!$isWeb) {
                Write-NewTestFile (Join-Path $out 'inventory.json') (ConvertTo-Json -InputObject @($Context.Controls.Id))
            }
            $tool = Invoke-TestTool $Context @($helper, '--visual', $fixture, $file, $out, $Context.VisualIdleSeconds) '' (165 + $Context.VisualIdleSeconds)
            $elapsed = $timer.Elapsed.TotalMilliseconds
            $reason = Join-Path $out 'error.txt'
            $trx = Join-Path ([IO.Path]::GetDirectoryName($test)) "$fixture.trx"
            if ($tool.Code -eq 3) {
                New-TestFinding $case 'Failed' 'Private visual test timed out.' $elapsed
            } elseif ($tool.Code -eq 2) {
                New-TestFinding $case 'Skipped' 'Private desktop or background rendering unavailable. No foreground fallback.' $elapsed
            } elseif ($isWeb -and [IO.File]::Exists($trx)) {
                $results = @(Read-TestRun $trx 'Private WebView2')
                if ($results.Count -ne 1 -or $results[0].Name -notmatch 'Imported_wallpaper_appears_through_the_page_surface') {
                    New-TestFinding $case 'Failed' 'Unexpected WebView2 test selection.' $elapsed
                } elseif ($tool.Code -and $results[0].Outcome -ne 'Failed') {
                    New-TestFinding $case 'Failed' 'WebView2 test host failed.' $elapsed
                } elseif ($results[0].Outcome -eq 'Passed') {
                    $inputMetric = Read-TestMetric $out 'theme-input'
                    if (!(Test-WebViewInput $inputMetric) -or
                        !(Test-VisualCaptures $out (Get-VisualCaptures WebView)) -or
                        ($installed -and !(Test-InstalledStyles $inputMetric['installed'])) -or
                        (!$installed -and $null -ne $inputMetric['installed'])) {
                        New-TestFinding $case 'Failed' 'Incomplete WebView2 button, paint or screenshot coverage.' $elapsed
                    } else {
                        if ($installed) { $null = $versions.Add($inputMetric.installed.version) }
                        New-TestFinding $case 'Passed' '' $elapsed @{
                            Test = $results[0].Name; Runs = $inputMetric.runs.Count
                            Activations = $inputMetric.runs.Count * $inputMetric.runs[0].buttons.Count
                            LabelChecks = ($inputMetric.runs | ForEach-Object { $_.labels.Count } | Measure-Object -Sum).Sum
                            Version = if ($installed) { $inputMetric.installed.version } else { $null }
                            StartupCases = if ($installed) { $inputMetric.installed.startupCases.Count } else { 0 }
                        }
                    }
                } else { New-TestFinding $case $results[0].Outcome $results[0].Reason $elapsed }
            } elseif ($tool.Code -or $isWeb) {
                $details = if ([IO.File]::Exists($reason)) { [IO.File]::ReadAllText($reason) } else { 'Private fixture did not complete.' }
                New-TestFinding $case 'Failed' $details $elapsed
            } elseif ($installed) {
                $registration = Read-TestMetric $out 'installed'
                $findings = @(Get-InstalledFindings $registration ($fixture.Substring(10)) $elapsed)
                if ($findings[0].Outcome -eq 'Passed' -and !(Test-VisualCaptures $out 'installed-package')) {
                    $findings[0] = New-TestFinding $findings[0].Name 'Failed' 'Missing package screenshot.' $elapsed
                }
                if ($findings.Count -gt 1 -and $findings[1].Outcome -eq 'Passed' -and
                    !(Test-VisualCaptures $out 'installed-preflight')) {
                    $findings[1] = New-TestFinding $findings[1].Name 'Failed' 'Missing preflight screenshot.' $elapsed
                }
                if ($findings[0].Outcome -eq 'Passed') { $null = $versions.Add($registration.Version) }
                $findings
            } else {
                $layout = Read-TestMetric $out 'layout'
                if (!(Test-VisualLayout $layout $fixture)) {
                    New-TestFinding $case 'Failed' 'Missing WinUI controls, warning layouts or page measurements.' $elapsed
                } else {
                    $actions = Read-TestMetric $out 'theme-clicks'
                    if (!(Test-ControlActions $actions $Context.Controls $fixture) -or
                        !(Test-VisualCaptures $out (Get-VisualCaptures Manager)) -or
                        !(Test-FixtureInventory $layout $actions $Context.Controls)) {
                        New-TestFinding $case 'Failed' 'Incomplete WinUI inventory, hit tests, label pixels, click outcomes or screenshots.' $elapsed
                        continue
                    }
                    $layout.ActionCount = $actions.Actions.Count
                    $layout.PaintCount = @($actions.Actions | Where-Object LumaRange).Count
                    $layout.TrayCount = $actions.TrayCommands.Count
                    $layout.ButtonCount = @($Context.Controls | Where-Object Kind -in 'Button','HyperlinkButton').Count
                    Add-FixtureObservations $Context $layout
                    New-TestFinding $case 'Passed' '' $elapsed $layout
                }
            }
        } catch {
            $reason = 'Private fixture execution or result parsing failed. ' + $_.Exception.GetType().Name
            New-TestFinding $case 'Failed' $reason $timer.Elapsed.TotalMilliseconds
        }
    }
    if ($versions.Count -gt 1) {
        New-TestFinding 'Installed ChatGPT version stability' 'Failed' 'The registered version changed across fixtures.'
    }
}
