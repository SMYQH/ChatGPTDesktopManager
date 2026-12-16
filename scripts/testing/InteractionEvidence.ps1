# Compare the recorded actions with the fixture's actual button inventory.
function Get-ThemeButtonIds {
    $path = Join-Path $PSScriptRoot '../../tests/ChatGPTDesktopManager.Windows.Tests/Fixtures/ThemeSurfaces.html'
    $html = [IO.File]::ReadAllText($path)
    foreach ($button in [regex]::Matches($html, '<button\b[^>]*>')) {
        $match = [regex]::Match($button.Value, '\sid="([a-zA-Z][a-zA-Z0-9_-]*)"')
        if (!$match.Success) { throw 'Synthetic button requires a stable id.' }
        $match.Groups[1].Value
    }
}

function Test-ButtonSet($Actual, [string[]] $Expected) {
    if ($Actual -isnot [array] -or $Actual.Length -ne $Expected.Length) { return $false }
    $ids = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    foreach ($id in $Actual) {
        if ($id -isnot [string] -or !$ids.Add($id)) { return $false }
    }
    return $ids.SetEquals($Expected)
}

function Test-ThemeClickMatrix($Metric) {
    $ids = @(Get-ThemeButtonIds)
    if ($Metric -isnot [Collections.IDictionary] -or $ids.Count -lt 54 -or
        !(Test-ButtonSet $Metric['ids'] $ids) -or !(Test-ButtonSet $Metric['plan'] $ids) -or
        $Metric['cases'] -isnot [array] -or $Metric.cases.Count -ne 57) { return $false }
    $seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    foreach ($case in $Metric.cases) {
        if ($case -isnot [Collections.IDictionary] -or $case['mode'] -isnot [string] -or
            $case.mode -cnotin 'light','dark','system' -or $case['palette'] -isnot [string] -or
            $case.palette -cnotin 'native','tidepool','iris','ember' -or !$case.Contains('transparency') -or
            !(Test-MeasurementValue $case['clicks']) -or $case.clicks -ne $ids.Length) { return $false }
        $value = $case.transparency
        if ($null -eq $value) {
            if ($case.palette -ceq 'native') { return $false }
        } elseif (!(Test-MeasurementValue $value) -or $value -notin 0,30,60,100) { return $false }
        if (!$seen.Add("$($case.mode)/$($case.palette)/$value")) { return $false }
    }
    return $true
}

function Test-InstalledIdentity($Record) {
    if ($Record -isnot [Collections.IDictionary] -or $Record['Family'] -isnot [string] -or
        $Record.Family -cne 'OpenAI.Codex_2p2nqsd0c76g0' -or $Record['Version'] -isnot [string] -or
        $Record.Version -cnotmatch '^\d{1,5}(\.\d{1,5}){3}$') { return $false }
    foreach ($part in $Record.Version.Split('.')) { if ([int]$part -gt 65535) { return $false } }
    return $true
}

function Test-InstalledStyles($Record) {
    if ($Record -isnot [Collections.IDictionary] -or $Record['family'] -isnot [string] -or
        $Record['version'] -isnot [string] -or !(Test-InstalledIdentity @{ Family = $Record.family; Version = $Record.version }) -or
        $Record['verifiedPaint'] -isnot [bool] -or !$Record.verifiedPaint) { return $false }
    $sources = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    foreach ($name in 'headerHash','baseHash','startupHash') {
        if ($Record[$name] -isnot [string] -or $Record[$name] -cnotmatch '\A[A-F0-9]{64}\z' -or
            !$sources.Add($Record[$name])) { return $false }
    }
    $expected = @(foreach ($mode in 'light','dark') {
        "$mode/native/image"
        foreach ($palette in 'tidepool','iris','ember') {
            "$mode/$palette/gradient"
            "$mode/$palette/image"
        }
    })
    return Test-ButtonSet $Record['startupCases'] $expected
}

function Get-InstalledFindings($Record, [string] $Language, [double] $Elapsed) {
    $name = "Installed ChatGPT package $Language"
    $process = "Running ChatGPT preflight $Language"
    if ($Record -isnot [Collections.IDictionary] -or $Record['Language'] -isnot [string] -or
        $Record.Language -cne $Language -or $Record['Registered'] -isnot [bool]) {
        New-TestFinding $name 'Failed' 'Invalid registration evidence.' $Elapsed
        return
    }
    if (!$Record.Registered) {
        New-TestFinding $name 'NotRun' 'No registered ChatGPT package.' $Elapsed
        New-TestFinding $process 'NotRun' 'Requires a verified registration.'
        return
    }
    if (!(Test-InstalledIdentity $Record) -or $Record['Store'] -isnot [bool] -or !$Record.Store -or
        $Record['VersionDisplayed'] -isnot [bool] -or !$Record.VersionDisplayed) {
        New-TestFinding $name 'Failed' 'Store identity or displayed version unverified.' $Elapsed
        return
    }
    New-TestFinding $name 'Passed' '' $Elapsed @{ Language = $Language; Version = $Record.Version }
    if ($Record['ProcessCheck'] -is [string] -and $Record.ProcessCheck -ceq 'NoVerifiedProcess' -and
        $Record['Actions'] -is [array] -and !$Record.Actions.Length) {
        New-TestFinding $process 'NotRun' 'No verified running ChatGPT process or process access unavailable.'
        return
    }

    $ids = 'TidepoolPalette','StartButton','CloseForEnableButton','ThemeCloseForEnableTitle.CloseButton'
    $outcomes = 'PreviewTidepool','RunningChatGPT','Open-ThemeCloseForEnableTitle','Dismiss'
    $theme = if ($Language -ceq 'en-US') { 'Light' } else { 'Dark' }
    $valid = $Record['ProcessCheck'] -is [string] -and $Record.ProcessCheck -ceq 'BlockedAndDismissed' -and
        $Record['Actions'] -is [array] -and $Record.Actions.Length -eq $ids.Length
    for ($index = 0; $valid -and $index -lt $ids.Length; $index++) {
        $action = $Record.Actions[$index]
        $valid = $action -is [Collections.IDictionary] -and (Test-MeasurementValue $action['Sequence']) -and
            $action.Sequence -eq ($index + 1) -and $action['Id'] -is [string] -and $action.Id -ceq $ids[$index] -and
            $action['Theme'] -is [string] -and $action.Theme -ceq $theme -and
            $action['Outcome'] -is [string] -and $action.Outcome -ceq $outcomes[$index] -and
            $action['HitTest'] -is [bool] -and $action.HitTest -and (Test-MeasurementValue $action['LumaRange']) -and
            $action.LumaRange -ge 40 -and $action.LumaRange -le 255 -and $action['Pattern'] -is [string] -and
            (($index -eq 0 -and $action.Pattern -ceq 'SelectionItem') -or
                ($index -gt 0 -and $action.Pattern -ceq 'Invoke' -and (Test-MeasurementValue $action['Clicks']) -and $action.Clicks -eq 1))
    }
    if (!$valid) { New-TestFinding $process 'Failed' 'Preflight or safe dismissal evidence is incomplete.' }
    else { New-TestFinding $process 'Passed' '' 0 @{ Language = $Language; Version = $Record.Version } }
}

function Get-VisualCaptures([string] $Kind) {
    if ($Kind -eq 'WebView') {
        '01-before','02-applied','03-restored','04-fully-transparent','05-fully-opaque'
        foreach ($mode in 'light','dark') {
            foreach ($palette in 'native','tidepool','iris','ember') { "$palette-$mode" }
            foreach ($route in 'file','changes','settings','manage') { "ember-$mode-$route" }
        }
    } elseif ($Kind -eq 'Manager') {
        'applied','blocked','confirmation','retry'
        foreach ($mode in 'Light','Dark') {
            foreach ($state in 'Tidepool','Iris','Ember','Draft','Reopened') { "$mode-$state" }
            foreach ($width in 420,1160) {
                "$mode-$width"
                "$mode-$width-recovery"
                foreach ($page in 'Install','Appearance','Settings','Diagnostics') { "$page-$mode-$width" }
            }
        }
    } else { throw 'Unknown fixture capture kind.' }
}

# Open only the expected files under the test-owned output. The fixture checks pixels in memory.
function Test-VisualCaptures([string] $Directory, [string[]] $Names) {
    if (!$Names.Count) { return $false }
    foreach ($name in $Names) {
        $file = [IO.FileInfo]::new((Join-Path $Directory "$name.png"))
        if (!$file.Exists -or $file.Length -lt 57 -or $file.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) {
            return $false
        }
        $reader = [IO.BinaryReader]::new($file.OpenRead())
        try {
            if ([Convert]::ToHexString($reader.ReadBytes(16)) -cne '89504E470D0A1A0A0000000D49484452') { return $false }
            $reader.BaseStream.Position = $reader.BaseStream.Length - 12
            if ([Convert]::ToHexString($reader.ReadBytes(12)) -cne '0000000049454E44AE426082') { return $false }
        } finally { $reader.Dispose() }
    }
    return $true
}

function Test-WebViewInput($Metric) {
    $ids = @(Get-ThemeButtonIds)
    if ($Metric -isnot [Collections.IDictionary] -or $Metric['forcedColors'] -isnot [bool] -or
        !$Metric.forcedColors -or $Metric['runs'] -isnot [array] -or $Metric.runs.Length -ne 56 -or
        $Metric['feedback'] -isnot [array] -or $Metric.feedback.Length -ne 18) { return $false }
    $captures = @(foreach ($mode in 'light','dark') {
        foreach ($route in 'file','changes','settings','manage') { "$mode-$route" }
    })
    if (!(Test-ButtonSet $Metric['captures'] $captures)) { return $false }
    $feedback = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    foreach ($control in $Metric.feedback) {
        if ($control -isnot [Collections.IDictionary] -or $control['id'] -isnot [string] -or
            $control.id -cnotin 'send','history','general' -or $control['mode'] -isnot [string] -or
            $control.mode -cnotin 'light','dark' -or $control['palette'] -isnot [string] -or
            $control.palette -cnotin 'tidepool','iris','ember' -or
            !$feedback.Add("$($control.mode)/$($control.id)/$($control.palette)")) { return $false }
    }
    $seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    foreach ($run in $Metric.runs) {
        if ($run -isnot [Collections.IDictionary] -or $run['mode'] -isnot [string] -or
            $run.mode -cnotin 'light','dark' -or $run['input'] -isnot [string] -or $run.input -cnotin 'Space','pointer' -or
            $run['palette'] -isnot [string] -or $run.palette -cnotin 'native','tidepool','iris','ember' -or
            $run['wallpaper'] -isnot [bool] -or (!$run.wallpaper -and $run.palette -ceq 'native') -or
            !(Test-MeasurementValue $run['viewport']) -or $run.viewport -lt 300 -or
            !(Test-MeasurementValue $run['paintChecks']) -or $run.paintChecks -ne $ids.Count -or
            !(Test-ButtonSet $run['buttons'] $ids)) { return $false }
        $narrow = $run.viewport -lt 700
        if (!$seen.Add("$($run.mode)/$($run.input)/$($run.palette)/$($run.wallpaper)/$narrow")) { return $false }
        $sample = "$($run.input)/$($run.palette)/$($run.wallpaper)/$narrow" -cin
            'pointer/tidepool/False/False','Space/native/True/False','pointer/iris/True/True','Space/ember/False/True'
        if ($run['labels'] -isnot [array] -or $run.labels.Length -ne $(if ($sample) { $ids.Length } else { 0 })) {
            return $false
        }
        for ($index = 0; $index -lt $run.labels.Length; $index++) {
            $label = $run.labels[$index]
            if ($label -isnot [Collections.IDictionary] -or $label['id'] -isnot [string] -or
                $label.id -cne $run.buttons[$index] -or !(Test-MeasurementValue $label['range']) -or
                $label.range -lt 40 -or $label.range -gt 255) { return $false }
        }
    }
    return $true
}

function Get-ActionPatterns($Controls) {
    foreach ($control in $Controls) {
        $pattern = switch ($control.Kind) {
            { $_ -in 'Button','HyperlinkButton' } { 'Invoke' }
            { $_ -in 'RadioButton','NavigationViewItem','ListView' } { 'SelectionItem' }
            { $_ -in 'ToggleSwitch','CheckBox' } { 'Toggle' }
            'Slider' { 'RangeValue' }
            'ScrollViewer' { if ($control.Id -ceq 'BodyScroll') { 'Scroll' } }
            'ComboBox' { 'ExpandCollapse'; 'XamlSelection' }
            'TextBox' { if ($control.Id -ceq 'CacheDirectoryInput') { 'XamlText' } }
        }
        foreach ($name in $pattern) { [pscustomobject]@{ Id = $control.Id; Pattern = $name } }
    }
    foreach ($dialog in 'ThemeCloseForEnableTitle','CommunityConfirmTitle','DiagnosticClearTitle','PackageCloseTitle',
        'PackageUninstallTitle','PackageCleanupTitle','PackageLocalTitle','ThemeRestoreTitle','ThemeForceExitTitle') {
        foreach ($name in 'CloseButton','PrimaryButton') {
            [pscustomobject]@{ Id = "$dialog.$name"; Pattern = 'Invoke' }
        }
    }
    foreach ($notice in 'ProtocolNotice','Feedback') {
        [pscustomobject]@{ Id = "$notice.CloseButton"; Pattern = 'Invoke' }
    }
    [pscustomobject]@{ Id = 'Cleanup'; Pattern = 'Toggle' }
    [pscustomobject]@{ Id = 'Navigation.TogglePaneButton'; Pattern = 'Invoke' }
    [pscustomobject]@{ Id = 'CacheDirectoryInput.DeleteButton'; Pattern = 'Invoke' }
}

function Test-ControlActions($Metric, $Controls, [string] $Language) {
    if ($Metric -isnot [Collections.IDictionary] -or $Metric['Language'] -isnot [string] -or
        $Metric.Language -cne $Language -or $Metric['Actions'] -isnot [array]) { return $false }
    $tray = @(foreach ($theme in 'Light','Dark') {
        foreach ($key in 'TrayOpen','ThemePause.Content','ThemeResume.Content','ThemeRestore.Content','TrayExit') {
            "$theme/$key"
        }
    })
    if (!(Test-ButtonSet $Metric['TrayCommands'] $tray)) { return $false }
    $radio = @($Controls | Where-Object Kind -eq 'RadioButton' | ForEach-Object Id)
    $expected = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    foreach ($entry in Get-ActionPatterns $Controls) {
        foreach ($theme in 'Light','Dark') {
            if (!$expected.Add("$theme/$($entry.Id)/$($entry.Pattern)")) { return $false }
        }
    }
    $seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    $index = 0
    foreach ($action in $Metric.Actions) {
        $index++
        if ($action -isnot [Collections.IDictionary] -or !(Test-MeasurementValue $action['Sequence']) -or
            $action.Sequence -ne $index -or $action['HitTest'] -isnot [bool] -or !$action.HitTest) { return $false }
        foreach ($key in 'Id','Theme','Pattern','Outcome') {
            if ($action[$key] -isnot [string] -or [string]::IsNullOrWhiteSpace($action[$key])) { return $false }
        }
        foreach ($key in 'Width','Height','X','Y','ElapsedMs') {
            if (!(Test-MeasurementValue $action[$key])) { return $false }
        }
        if ($action.Width -le 0 -or $action.Height -le 0 -or
            ($action.Pattern -ceq 'Invoke' -and (!(Test-MeasurementValue $action['Clicks']) -or $action.Clicks -ne 1))) {
            return $false
        }
        $key = "$($action.Theme)/$($action.Id)/$($action.Pattern)"
        if (!$expected.Contains($key)) { return $false }
        if ($action.Pattern -ceq 'Invoke' -or $action.Id -cin $radio) {
            if (!(Test-MeasurementValue $action['LumaRange']) -or $action.LumaRange -lt 40 -or
                $action.LumaRange -gt 255) { return $false }
        }
        $null = $seen.Add($key)
    }
    return $seen.SetEquals($expected)
}

# Keep read-only, progress and warning observations distinct from verified actions.
function Test-FixtureInventory($Layout, $Metric, $Controls) {
    $observed = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    foreach ($control in $Layout.Controls) {
        if ($control -isnot [Collections.IDictionary] -or $control['Kind'] -isnot [string] -or
            $control['Id'] -isnot [string] -or $control['LaidOut'] -isnot [bool]) { return $false }
        if ($control.LaidOut) { $null = $observed.Add("$($control.Kind)/$($control.Id)") }
    }
    if (!$observed.SetEquals([string[]]@($Controls | ForEach-Object { "$($_.Kind)/$($_.Id)" }))) { return $false }
    $ids = @($Controls.Id)
    $exercised = @($Metric.Actions.Id | Where-Object { $_ -cin $ids } | Sort-Object -Unique)
    return Test-ButtonSet $Layout['Exercised'] $exercised
}
