. "$PSScriptRoot/InteractionEvidence.ps1"

function Read-TestMetric([string] $Directory, [string] $Name) {
    $file = Join-Path $Directory ($Name + '.json')
    if ([IO.File]::Exists($file)) { [IO.File]::ReadAllText($file) | ConvertFrom-Json -AsHashtable -NoEnumerate }
}

function Test-WallpaperWorkload($Metric) {
    # PowerShell compares arrays by filtering them and converts strings to booleans for a boolean left operand.
    if ($Metric -isnot [Collections.IDictionary] -or $Metric['fixture'] -isnot [string] -or
        $Metric.fixture -notmatch '^[0-9a-f]{64}$' -or $Metric['data'] -isnot [Collections.IDictionary]) {
        return $false
    }
    foreach ($key in 'browser','scope') {
        if ($Metric[$key] -isnot [string] -or [string]::IsNullOrWhiteSpace($Metric[$key])) { return $false }
    }
    $viewport = $Metric.data['viewport']
    if ($viewport -isnot [array] -or $viewport.Length -ne 2) { return $false }
    foreach ($value in $Metric.data['elements'], $viewport[0], $viewport[1]) {
        if (($value -isnot [long] -and $value -isnot [int]) -or $value -le 0) { return $false }
    }
    return $true
}

function Test-MatchingWallpaperWorkload($Previous, $Current) {
    return (Test-WallpaperWorkload $Previous) -and (Test-WallpaperWorkload $Current) -and
        $Previous.fixture -eq $Current.fixture -and $Previous.scope -ceq $Current.scope -and
        $Previous.browser -ceq $Current.browser -and $Previous.data.elements -eq $Current.data.elements -and
        ($Previous.data.viewport -join ',') -eq ($Current.data.viewport -join ',')
}

function Test-TimingInputsChanged([object[]] $Checks) {
    foreach ($check in $Checks) {
        if ($check.Name -in 'Source stability','Test suite stability' -and $check.Outcome -ne 'Passed') {
            return $true
        }
    }
    return $false
}

$WallpaperTimingPaths = [ordered]@{
    switch = 'states.applied.switch.sync.meanMs'
    conversation = 'states.applied.conversation.sync.meanMs'
    history = 'states.applied.history.sync.meanMs'
    settings = 'states.applied.settings.sync.meanMs'
    sidebar = 'states.applied.sidebar.sync.meanMs'
    scroll = 'states.applied.scroll.frame.p95Ms'
    slider = 'slider.meanMs'
    apply = 'applyMs'
    recheck = 'recheckMs'
}

function Test-MeasurementValue($Value) {
    return ($Value -is [double] -or $Value -is [long] -or $Value -is [int]) -and
        [double]::IsFinite($Value) -and $Value -ge 0
}

function Get-WallpaperValue($Data, [string] $Path) {
    # Read each key directly so the pipeline cannot unwrap an array into a scalar timing.
    $value = $Data
    foreach ($part in $Path.Split('.')) {
        if ($value -isnot [Collections.IDictionary]) { return }
        $value = $value[$part]
    }
    if (Test-MeasurementValue $value) { $value }
}

function Compare-WallpaperTiming($Context, [object[]] $StabilityChecks = @()) {
    if (Test-TimingInputsChanged $StabilityChecks) {
        New-TestFinding 'Performance comparison' 'Skipped' 'Source or tests changed during this run.'
        return
    }
    try {
        $current = Read-TestMetric $Context.Output 'wallpaper'
        $previous = Read-TestMetric $Context.Baseline 'wallpaper'
        $records = @($previous, $current)
        $matchesRun = (Test-MatchingWallpaperWorkload $previous $current) -and
            $current.browser -ceq $Context['BrowserVersion']
        if ($matchesRun -and [IO.File]::Exists((Join-Path $Context.Baseline 'report.json'))) {
            # A browser update can leave raw timings that the original report rejected.
            $report = Read-TestMetric $Context.Baseline 'report'
            $matchesRun = $report -is [Collections.IDictionary] -and $report.Environment.Browser -is [string] -and
                $report.Environment.Browser -ceq $previous.browser -and
                (Test-MatchingWallpaperWorkload $report.Performance.Wallpaper $previous)
            if ($matchesRun) {
                foreach ($phase in $report['Phases']) {
                    if ($phase.Mode -eq 'Headless' -and (Test-TimingInputsChanged $phase.Tests)) {
                        New-TestFinding 'Performance comparison' 'Skipped' 'Source or tests changed during the baseline run.'
                        return
                    }
                }
                $records += $report.Performance.Wallpaper
            }
        }
    } catch { $matchesRun = $false }
    if (!$matchesRun) {
        New-TestFinding 'Performance comparison' 'Skipped' 'A matching fixture, viewport and browser are required.'
        return
    }
    foreach ($metric in $WallpaperTimingPaths.Keys) {
        $values = @(foreach ($record in $records) { Get-WallpaperValue $record.data $WallpaperTimingPaths[$metric] })
        if ($values.Count -ne $records.Count -or $values[0] -le 0) {
            New-TestFinding "Synthetic $metric timing" 'Skipped' 'A valid positive baseline and current measurement are required.'
            continue
        }
        if ($values.Count -eq 3 -and $values[2] -ne $values[0]) {
            New-TestFinding "Synthetic $metric timing" 'Skipped' 'The baseline measurement differs from its run report.'
            continue
        }
        $data = @{ PreviousMs = $values[0]; CurrentMs = $values[1] }
        if ($values[1] -gt $values[0] * 1.30 -and $values[1] -gt $values[0] + 2) {
            New-TestFinding "Synthetic $metric timing" 'Failed' 'Exceeded the explicit baseline by over 30% and 2 ms. Recheck on an idle host.' 0 $data
        } else {
            New-TestFinding "Synthetic $metric timing" 'Passed' '' 0 $data
        }
    }
}

function Get-ControlCoverage($Controls) {
    $coverage = [ordered]@{ Inventory = $Controls.Count; Fixture = 0; LaidOut = 0; Exercised = 0; Bound = 0; Unobserved = 0 }
    foreach ($item in $Controls) {
        if ($item.Observed) { $coverage.Bound++ }
        if ($item.Fixture.Count) {
            $coverage.Fixture++
            if ($item.Fixture.Observations | Where-Object LaidOut) { $coverage.LaidOut++ }
            if ($item.Fixture | Where-Object Exercised) { $coverage.Exercised++ }
        } elseif (!$item.Observed) { $coverage.Unobserved++ }
    }
    $coverage
}

function Format-WallpaperValue($Data, [string] $Path, [string] $Unit = '') {
    $value = Get-WallpaperValue $Data $Path
    if ($null -ne $value) { return "$value$Unit" }
    # These metrics have independent skip results. Other required fields still fail an incomplete report.
    if ($Path -in $WallpaperTimingPaths.Values) { return 'unavailable' }
    throw 'Incomplete wallpaper measurement.'
}

function Test-HeadlessMetric([string] $Name, $Metric) {
    if ($Name -eq 'wallpaper') { return Test-WallpaperWorkload $Metric }
    if ($Metric -isnot [Collections.IDictionary] -or $Metric['scope'] -isnot [string] -or
        [string]::IsNullOrWhiteSpace($Metric.scope)) { return $false }
    if ($Name -eq 'theme-clicks') { return Test-ThemeClickMatrix $Metric }
    if ($Name -eq 'palette-workload') {
        if (!(Test-WallpaperWorkload $Metric) -or $Metric['palette'] -isnot [string] -or
            $Metric.palette -cne 'tidepool') { return $false }
        foreach ($path in $WallpaperTimingPaths.Values) {
            if ($null -eq (Get-WallpaperValue $Metric.data $path)) { return $false }
        }
        foreach ($key in 'sliderDecodes','navigationWrites','remainingSheets','remainingRows') {
            if (!(Test-MeasurementValue $Metric.data[$key]) -or $Metric.data[$key] -ne 0) { return $false }
        }
        return $Metric.data['restored'] -is [bool] -and $Metric.data.restored
    }
    if ($Name -eq 'wallpaper-controls') {
        foreach ($key in 'structure','protectedSurfaces','glass','idleControls','controlStates') {
            if ($Metric[$key] -isnot [array] -or !$Metric[$key].Length) { return $false }
            foreach ($item in $Metric[$key]) {
                if ($item -isnot [string] -or [string]::IsNullOrWhiteSpace($item)) { return $false }
            }
        }
        if ($Metric['cases'] -isnot [array] -or !$Metric.cases.Length) { return $false }
        foreach ($case in $Metric.cases) {
            if ($case -isnot [Collections.IDictionary] -or $case['theme'] -isnot [string] -or
                [string]::IsNullOrWhiteSpace($case.theme) -or !(Test-MeasurementValue $case['transparency']) -or
                !(Test-MeasurementValue $case['surfacePercent']) -or $case.transparency + $case.surfacePercent -ne 100) {
                return $false
            }
        }
        return $true
    }
    foreach ($key in 'before','after','request') {
        if ($Metric[$key] -isnot [Collections.IDictionary] -or !$Metric[$key].Count) { return $false }
    }
    if (!(Test-MeasurementValue $Metric['importMs']) -or !(Test-MeasurementValue $Metric['saveMs'])) { return $false }
    foreach ($samples in $Metric['previewMs'], $Metric['validatedLoadMs'],
        $Metric.request['buildMs'], $Metric.request['allocatedBytes']) {
        if ($samples -isnot [array] -or !$samples.Length) { return $false }
        foreach ($sample in $samples) {
            if (!(Test-MeasurementValue $sample)) { return $false }
        }
    }
    return $true
}

function Format-HeadlessMetric([string] $Name, $Metric) {
    if ($Name -eq 'wallpaper') {
        $w = $Metric.data
        ''
        '## Synthetic browser workload'
        ''
        "Browser $($Metric.browser), $($w.elements) elements. Software rendering. Frame gaps estimate missed 60 Hz intervals."
        ''
        '| State | Scroll FPS | Scroll p95 ms | Missed | Switch sync ms | Switch max gap ms | Conversation sync ms | History sync ms |'
        '| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |'
        $columns = 'scroll.fps','scroll.frame.p95Ms','scroll.estimatedMissed60Hz','switch.sync.meanMs',
            'switch.frame.maxMs','conversation.sync.meanMs','history.sync.meanMs'
        foreach ($state in 'plain','applied','paused','resumed','restored') {
            $row = foreach ($column in $columns) { Format-WallpaperValue $w "states.$state.$column" }
            "| $state | $($row -join ' | ') |"
        }
        ''
        "Apply $(Format-WallpaperValue $w 'applyMs' ' ms'). Verify $(Format-WallpaperValue $w 'recheckMs' ' ms'). " +
            "Resume $(Format-WallpaperValue $w 'resumeMs' ' ms'). Mean tint $(Format-WallpaperValue $w 'slider.meanMs' ' ms')."
        "Slider image decodes $($w.sliderDecodes). Navigation writes $($w.navigationWrites). [Raw benchmark](wallpaper.json)."
    } elseif ($Name -eq 'palette-workload') {
        ''
        $w = $Metric.data
        "[Tidepool and large wallpaper](palette-workload.json) on $($w.elements) synthetic elements. " +
            "Apply $($w.applyMs) ms. Verify $($w.recheckMs) ms. Mean tint $($w.slider.meanMs) ms. " +
            "Applied scroll p95 $($w.states.applied.scroll.frame.p95Ms) ms. " +
            "Slider decodes $($w.sliderDecodes). Navigation writes $($w.navigationWrites)."
    } elseif ($Name -eq 'theme-clicks') {
        "[Synthetic browser interactions](theme-clicks.json) covered $($Metric.ids.Count) buttons in $($Metric.cases.Count) cases, " +
            "$($Metric.ids.Count * $Metric.cases.Count) DOM activations with hit testing and focus."
    } elseif ($Name -eq 'wallpaper-controls') {
        ''
        "[Synthetic wallpaper cases](wallpaper-controls.json) cover $($Metric.structure.Count) structural and $($Metric.protectedSurfaces.Count) protected surfaces."
        "Tested $($Metric.idleControls.Count) control types across $($Metric.controlStates.Count) states and $($Metric.cases.Count) theme and transparency combinations."
    } elseif ($Name -eq 'manager-workload') {
        '[Manager workload](manager-workload.json)'
    }
}

function Write-TestReport($Context, [string] $Mode, [object[]] $Phases, [DateTimeOffset] $Started) {
    # A cancelled test can leave a partial measurement file. Preserve the other results and report the failure.
    $metrics = @{}
    $markdown = @{}
    foreach ($phase in $Phases | Where-Object Mode -eq 'Headless') {
        $complete = (Get-TestExitCode $phase.Summary) -eq 0
        foreach ($name in 'wallpaper','wallpaper-controls','manager-workload','theme-clicks','palette-workload') {
            if (![IO.File]::Exists((Join-Path $Context.Output "$name.json"))) {
                # Failed or skipped tests may legitimately have no measurements.
                if ($complete) {
                    $phase.Tests += New-TestFinding "$name.json" 'Failed' 'The suite passed but its measurement file is missing.'
                }
                continue
            }
            try {
                $metric = Read-TestMetric $Context.Output $name
                if (!(Test-HeadlessMetric $name $metric)) { throw 'Incomplete measurement.' }
                # The benchmark re-reads the executable version after exercising the browser.
                if ($name -in 'wallpaper','palette-workload' -and $Context['BrowserVersion'] -cne $metric.browser) {
                    $phase.Tests += New-TestFinding "$name.json" 'Failed' 'The browser version changed or could not be verified. Repeat the run.'
                    continue
                }
                if ($name -eq 'palette-workload' -and $metrics['wallpaper'] -and
                    !(Test-MatchingWallpaperWorkload $metrics.wallpaper $metric)) {
                    throw 'Unmatched palette workload.'
                }
                $markdown[$name] = @(Format-HeadlessMetric $name $metric)
                if ($name -eq 'wallpaper' -and !$Context['Baseline']) {
                    foreach ($timing in $WallpaperTimingPaths.Keys) {
                        if ($null -eq (Get-WallpaperValue $metric.data $WallpaperTimingPaths[$timing])) {
                            $phase.Tests += New-TestFinding "Synthetic $timing timing" 'Skipped' 'A valid current measurement is required.'
                        }
                    }
                }
                $metrics[$name] = $metric
            }
            catch {
                $phase.Tests += New-TestFinding "$name.json" 'Failed' 'The measurement file is incomplete or unreadable.'
            }
        }
        $phase.Summary = Get-TestSummary $phase.Tests
    }
    $cases = @($Phases | ForEach-Object { $_.Tests })
    $summary = Get-TestSummary $cases
    $code = Get-TestExitCode $summary
    $screenshots = @(foreach ($folder in 'synthetic-screenshots','isolated-webview','isolated-en-US','isolated-zh-Hans',
        'isolated-installed-webview','isolated-installed-en-US','isolated-installed-zh-Hans') {
        $shots = Join-Path $Context.Output $folder
        if (Test-Path -LiteralPath $shots) {
            Get-ChildItem -LiteralPath $shots -Filter '*.png' -File | Sort-Object Name |
                ForEach-Object { $folder + '/' + $_.Name }
        }
    })
    $coverage = Get-ControlCoverage $Context.Controls
    $notCovered = @(
        'Live wallpaper paint, ChatGPT and Codex page switching, private conversations, transient popups and interaction states.'
        'Seven real performance states, renderer CPU, GPU, VRAM, physical display FPS, tray soak and hardware acceleration.'
        'Full WinUI language, DPI, theme, contrast, keyboard and accessibility matrix. Inventory alone does not verify interaction.'
        'Separate acceptance only. Cold launch, close, force close, restart, install, update, removal, UAC, policy, clipboard, tray and wildcard socket.'
    )
    if ($Mode -eq 'Headless') { $notCovered += 'Headed checks were not requested. No existing windows were accessed.' }
    if ($Mode -eq 'Headed') { $notCovered += 'Headless checks were not requested.' }
    try { $sdk = (Invoke-TestTool $Context @('--version') -TimeoutSeconds 15).Text.Trim() }
    catch { $sdk = 'Unavailable' }
    $device = [ordered]@{ Windows = [Environment]::OSVersion.Version.ToString()
        Architecture = [Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString()
        LogicalProcessors = [Environment]::ProcessorCount; Platform = $Context.Platform
        PowerShell = $PSVersionTable.PSVersion.ToString(); SDK = $sdk
        Browser = $Context['BrowserVersion'] }
    $report = [ordered]@{
        Mode = $Mode; StartedUtc = $Started.ToString('o')
        Seconds = [Math]::Round(([DateTimeOffset]::UtcNow - $Started).TotalSeconds, 2)
        Environment = $device; Revision = $Context.Revision; Summary = $summary; ExitCode = $code
        Phases = $Phases; NotCovered = $notCovered; Screenshots = $screenshots; Inventory = 'controls.json'
        ControlCoverage = $coverage; SyntheticSurfaces = $metrics['wallpaper-controls']
        ThemeClicks = $metrics['theme-clicks']
        Performance = @{ Wallpaper = $metrics['wallpaper']; Palette = $metrics['palette-workload']
            ManagerWorkload = $metrics['manager-workload']
            BoundProcesses = @($cases | Where-Object { $_.Outcome -eq 'Passed' -and $_.Name -in $WindowChecks } |
                Where-Object { $_.Name -match 'samples|scroll' } | ForEach-Object { $_.Data }) }
    }
    Write-NewTestFile (Join-Path $Context.Output 'report.json') ($report | ConvertTo-Json -Depth 18)
    Write-NewTestFile (Join-Path $Context.Output 'controls.json') (ConvertTo-Json -InputObject $Context.Controls -Depth 8)
    $lines = @(
        "# $Mode test report"
        ''
        "Manager $($Context.Revision.Version) at $($Context.Revision.Commit). Local product changes = $($Context.Revision.Modified)."
        "Source SHA-256 $($Context.Revision.Source)."
        "Test suite SHA-256 $($Context.Revision.Harness)."
        "Started $($report.StartedUtc). Duration $($report.Seconds) s. Exit code $code."
        "Windows $($device.Windows) $($device.Architecture). Target $($device.Platform). SDK $($device.SDK). PowerShell $($device.PowerShell)."
        ''
        '| Mode | Total | Passed | Failed | Skipped | Not run | Seconds |'
        '| --- | ---: | ---: | ---: | ---: | ---: | ---: |'
        foreach ($phase in $Phases) {
            $s = $phase.Summary
            "| $($phase.Mode) | $($s.Total) | $($s.Passed) | $($s.Failed) | $($s.Skipped) | $($s.NotRun) | $($phase.Seconds) |"
        }
        if ($Phases.Count -gt 1) {
            "| Total | $($summary.Total) | $($summary.Passed) | $($summary.Failed) | $($summary.Skipped) | $($summary.NotRun) | $($report.Seconds) |"
        }
        ''
        foreach ($test in $cases) {
            if ($test.Outcome -ne 'Passed') { "- **$($test.Outcome)** $($test.Name). $($test.Reason)" }
        }
        $markdown['wallpaper']
        $markdown['palette-workload']
        $markdown['manager-workload']
        ''
        '## Control coverage'
        ''
        "Manager inventory $($coverage.Inventory). Private fixture observed $($coverage.Fixture), laid out $($coverage.LaidOut) and exercised $($coverage.Exercised)."
        "Bound manager observed $($coverage.Bound). Unobserved in both $($coverage.Unobserved). Presence alone cannot verify an interaction."
        $markdown['wallpaper-controls']
        $markdown['theme-clicks']
        foreach ($test in $cases) {
            if ($test.Outcome -eq 'Passed' -and $test.Name -like 'Private WinUI*') {
                $language = $test.Data.Language
                "- [WinUI $language layouts](isolated-$language/layout.json) and [interactions](isolated-$language/theme-clicks.json). " +
                    "$($test.Data.ActionCount) checks across light and dark. All $($test.Data.ButtonCount) XAML buttons and links invoked. " +
                    "$($test.Data.PaintCount) label pixel checks. $($test.Data.TrayCount) tray callbacks. External actions simulated."
            }
            if ($test.Outcome -eq 'Passed' -and $test.Name -like 'Private WebView2*') {
                "- [WebView2 inputs](isolated-webview/theme-input.json). $($test.Data.Activations) pointer and Space activations in synthetic content. Full paint check after every click. $($test.Data.LabelChecks) rendered label checks."
            }
            if ($test.Outcome -eq 'Passed' -and $test.Name -like 'Installed ChatGPT package *') {
                $language = $test.Data.Language
                "- [Store registration $language](isolated-installed-$language/installed.json). Version $($test.Data.Version) displayed in private WinUI."
            }
            if ($test.Outcome -eq 'Passed' -and $test.Name -like 'Running ChatGPT preflight *') {
                "- Running ChatGPT $($test.Data.Language). The manager blocked enable. The fixture dismissed the close prompt. No app activation, termination or debugger."
            }
            if ($test.Outcome -eq 'Passed' -and $test.Name -eq 'Installed ChatGPT styles in private WebView2') {
                "- [Installed ChatGPT $($test.Data.Version)](isolated-installed-webview/theme-input.json). $($test.Data.StartupCases) light and dark checks preserved the official startup page with scripts blocked. Separately, $($test.Data.Activations) pointer and Space activations on synthetic pages with installed CSS in private WebView2. Full paint check after every click. $($test.Data.LabelChecks) rendered label checks."
            }
            if ($test.Outcome -eq 'Passed' -and $test.Name -in $WindowChecks) {
                "- $($test.Name). See report.json for redacted observations."
            }
        }
        ''
        '## Coverage limits'
        ''
        $notCovered | ForEach-Object { "- $_" }
        ''
        "[All results](report.json) and [control inventory](controls.json). Inventory contains $($Context.Controls.Count) source controls."
        foreach ($shot in $screenshots) { "- [$shot]($shot)" }
    )
    Write-NewTestFile (Join-Path $Context.Output 'report.md') ($lines -join [Environment]::NewLine)
    Write-Host "$($summary.Total) checks. $($summary.Passed) passed, $($summary.Failed) failed, $($summary.Skipped) skipped, $($summary.NotRun) not run."
    return $code
}
