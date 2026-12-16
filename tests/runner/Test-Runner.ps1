#requires -Version 7.4
# These contracts never call the real probe, UI Automation or a live application.
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
foreach ($part in 'Common','Headless','Headed','Report') { . "$root/scripts/testing/$part.ps1" }
function Assert-Contract([string] $Name, [bool] $Condition) {
    if (!$Condition) {
        $failure = [InvalidOperationException]::new("Runner contract failed. $Name")
        $failure.Data['ContractName'] = $Name
        throw $failure
    }
    New-TestFinding $Name 'Passed'
}

Assert-Contract 'Headless never selects a desktop phase' ((Get-TestPhases 'Headless') -eq 'Headless')
Assert-Contract 'Headed never repeats unit tests' ((Get-TestPhases 'Headed') -eq 'Headed')
Assert-Contract 'All selects each phase in order' ((@(Get-TestPhases 'All') -join ',') -eq 'Headless,Headed')
& "$root/scripts/testing/Import-WarningLayout.ps1"
$warning = [WindowProbe.WarningLayout]::Measure(2, [Windows.Rect]::new(0,0,806,306),
    [Windows.Rect]::new(60,204,218,72), [Windows.Rect]::new(296,204,480,72))
Assert-Contract 'Load the CI warning measurement in PowerShell without a desktop provider' (
    $warning.RightDip -eq 15 -and $warning.BottomDip -eq 15 -and $warning.GapDip -eq 9)
$pass = New-TestFinding 'Synthetic' 'Passed'
$failure = New-TestFinding 'Synthetic' 'Failed'
$skipped = New-TestFinding 'Synthetic' 'Skipped'
$absent = New-TestFinding 'Synthetic' 'NotRun'
Assert-Contract 'Incomplete runs remain incomplete' ((Get-TestExitCode (Get-TestSummary @($skipped,$absent,$pass))) -eq 2)
Assert-Contract 'Failures outrank missing prerequisites' ((Get-TestExitCode (Get-TestSummary @($absent,$failure))) -eq 1)
Assert-Contract 'Empty runs cannot pass' ((Get-TestExitCode (Get-TestSummary @())) -eq 2)
$interrupted = @(Invoke-RunnerContracts {
    Assert-Contract 'First contract' $true
    Assert-Contract 'Example failure' $false
})
Assert-Contract 'Identify a failed safety assertion and retain earlier results' (
    $interrupted.Count -eq 2 -and $interrupted[0].Outcome -eq 'Passed' -and
    $interrupted[1].Outcome -eq 'Failed' -and $interrupted[1].Reason -like '*Example failure*')
$empty = @(Invoke-RunnerContracts {})
Assert-Contract 'Empty safety checks cannot be hidden by passing unit tests' (
    (Get-TestExitCode (Get-TestSummary (@($pass) + $empty))) -eq 1)
$unexpected = @(Invoke-RunnerContracts { 'private content' })
Assert-Contract 'Unexpected contract output never enters the report' (
    $unexpected.Count -eq 1 -and $unexpected[0].Outcome -eq 'Failed' -and
    ($unexpected | ConvertTo-Json) -notmatch 'private content')
$malformed = @(Invoke-RunnerContracts { [pscustomobject]@{ Name = 'Incomplete'; Outcome = 'Failed' } })
Assert-Contract 'Incomplete contract failures remain reportable' (
    $malformed.Count -eq 1 -and $malformed[0].Outcome -eq 'Failed' -and !!$malformed[0].Reason)

$windows = @{ DataDirectory = 'C:\Synthetic\test-data'; ManagerPid = 32; ManagerHwnd = 1234
    ChatGptPid = 45; ChatGptHwnd = 5678; ManagerStarted = $null; ChatGptStarted = $null
    ManagerPath = ''; ChatGptPath = ''; BindingPath = ''; SaveBinding = $false; Dedicated = $false
    ManagerScroll = $false; SyntheticChatScroll = $false; SampleSeconds = 1 }
$ctx = @{ Root = $root; Windows = $windows; Revision = Get-TestRevision $root; Controls = @(Get-ControlInventory $root)
    Platform = 'ARM64' }
function Invoke-TestTool { throw 'Desktop helper forbidden in runner contracts.' }
$missing = @(Invoke-HeadedChecks $ctx)
Assert-Contract 'No implicit consent for user windows' ($missing.Count -eq $WindowChecks.Count -and
    (Get-TestSummary $missing).NotRun -eq $WindowChecks.Count)
$combined = Get-TestSummary (@($pass) + $missing)
Assert-Contract 'All retains completed headless checks' ($combined.Passed -eq 1 -and $combined.NotRun -eq $WindowChecks.Count)
$windows.Dedicated = $true
$request = Get-WindowRequest $ctx
Assert-Contract 'Background interaction is opt-in' (!$request.ManagerScroll -and !$request.SyntheticChatScroll)
Assert-Contract 'The probe must verify the selected manager architecture' ($request.Platform -eq $ctx.Platform)
$hostArchitecture = [Runtime.InteropServices.RuntimeInformation]::ProcessArchitecture.ToString()
Assert-Contract 'The same executable cannot pass for both target architectures' (
    (Test-ManagerPlatform ([Environment]::ProcessPath) 'x64') -eq ($hostArchitecture -eq 'x64') -and
    (Test-ManagerPlatform ([Environment]::ProcessPath) 'ARM64') -eq ($hostArchitecture -eq 'ARM64'))
Assert-Contract 'Manager inventory IDs are distinct and cover both close paths' (
    ($ctx.Controls.Id | Sort-Object -Unique).Count -eq $ctx.Controls.Count -and
    'CloseForEnableButton' -in $ctx.Controls.Id -and 'ForceExitButton' -in $ctx.Controls.Id)

$fixture = [IO.Directory]::CreateTempSubdirectory('cdm-contract-')
try {
    $sharedParent = [IO.Directory]::CreateDirectory((Join-Path $fixture.FullName 'shared [data]')).FullName
    $reportFolder = [IO.Directory]::CreateDirectory((Join-Path $sharedParent 'run-fixture')).FullName
    $temporary = New-HeadlessDataDirectory $sharedParent 'run-fixture'
    Assert-Contract 'Headless reports and temporary data can share a parent without sharing files' (
        $temporary -ne $reportFolder -and [IO.Directory]::Exists($temporary) -and
        [IO.Path]::GetDirectoryName($temporary) -eq $sharedParent)
    $reused = $true
    try { $null = New-HeadlessDataDirectory $sharedParent 'run-fixture' }
    catch { $reused = $false }
    Assert-Contract 'Headless runs never adopt existing temporary directories' (!$reused)

    $app = [IO.Directory]::CreateDirectory((Join-Path $fixture.FullName 'src/ChatGPTDesktopManager.App'))
    $browserContext = @{ Browser = 'stale' }
    $explicitBrowser = Join-Path $fixture.FullName 'missing/chromium.exe'
    $unavailable = @(Set-TestBrowser $browserContext $explicitBrowser)
    Assert-Contract 'An invalid explicit browser reports a failure without aborting independent tests' (
        !$browserContext.Browser -and $unavailable.Count -eq 1 -and $unavailable[0].Outcome -eq 'Failed' -and
        $unavailable[0].Reason -like '*-BrowserPath*' -and !$unavailable[0].Reason.Contains($fixture.FullName))
    $browser = Join-Path $fixture.FullName 'chromium.exe'
    Write-NewTestFile $browser 'fixture'
    $configured = @(Set-TestBrowser $browserContext $browser)
    Assert-Contract 'Use only the specified browser when provided' (
        !$configured.Count -and $browserContext.Browser -ceq $browser)
    Write-NewTestFile (Join-Path $app.FullName 'ChatGPTDesktopManager.App.csproj') '<Project><Version>1.0.0</Version></Project>'
    $suite = [IO.Directory]::CreateDirectory((Join-Path $fixture.FullName 'tests'))
    $before = Get-TestRevision $fixture.FullName
    Write-NewTestFile (Join-Path $suite.FullName 'probe.cs') '// test input'
    $after = Get-TestRevision $fixture.FullName
    Assert-Contract 'Test-only changes alter evidence without invalidating the running product' (
        $before.Source -eq $after.Source -and $before.Harness -ne $after.Harness)
    $prepare = @{ Root = $fixture.FullName; Revision = $after; Platform = 'x64'
        Output = (Join-Path $fixture.FullName 'output'); Scratch = (Join-Path $fixture.FullName 'work') }
    $changedDuringPublish = & {
        function Invoke-TestTool($Context, $Arguments) {
            $destination = [IO.Directory]::CreateDirectory($Arguments[-1])
            Write-NewTestFile (Join-Path $destination.FullName 'ChatGPTDesktopManager.App.exe') 'fixture'
            Write-NewTestFile (Join-Path $app.FullName 'Edit.cs') '// edited during publish'
            @{ Code = 0 }
        }
        function Test-PreparedManager { $true }
        Invoke-PrepareManager $prepare
    }
    Assert-Contract 'Never distribute a build stamped with an earlier checkout' (
        $changedDuringPublish.Outcome -eq 'Failed' -and !(Test-Path -LiteralPath (Join-Path $prepare.Output 'manager')))
    $changedBeforePublish = Invoke-PrepareManager $prepare
    Assert-Contract 'Revalidate before preparing a manager after a long test run' (
        $changedBeforePublish.Outcome -eq 'Failed' -and $changedBeforePublish.Reason -like '*changed*')
    $nested = [IO.Directory]::CreateDirectory((Join-Path $fixture.FullName 'bin/checkout/src'))
    $checkout = $nested.Parent.FullName
    $empty = Get-InputFingerprint $checkout @('src')
    Write-NewTestFile (Join-Path $nested.FullName 'Feature.cs') '// product source'
    $source = Get-InputFingerprint $checkout @('src')
    $generated = [IO.Directory]::CreateDirectory((Join-Path $nested.FullName 'obj'))
    Write-NewTestFile (Join-Path $generated.FullName 'Feature.g.cs') '// generated output'
    Assert-Contract 'Only exclude generated directories inside the checkout' (
        $empty -ne $source -and (Get-InputFingerprint $checkout @('src')) -eq $source)
    $fakeTrx = Join-Path $fixture.FullName 'results.trx'
    Write-NewTestFile $fakeTrx @'
<TestRun><Results>
  <UnitTestResult testName="One" outcome="Passed" duration="00:00:01" />
  <UnitTestResult testName="Two" outcome="NotExecuted"><Output><StdOut>Missing browser</StdOut></Output></UnitTestResult>
  <UnitTestResult testName="Three(secret)" outcome="Failed"><Output><ErrorInfo><Message>token: private</Message></ErrorInfo></Output></UnitTestResult>
</Results></TestRun>
'@
    $read = @(Read-TestRun $fakeTrx 'Example')
    Assert-Contract 'TRX keeps failures, skips and reasons separate' (($read.Outcome -join ',') -eq 'Passed,Skipped,Failed' -and
        $read[1].Reason -eq 'Missing browser' -and ($read | ConvertTo-Json) -notmatch 'private|secret')
    $skippedTrx = Join-Path $fixture.FullName 'skipped.trx'
    Write-NewTestFile $skippedTrx @'
<TestRun><Results>
  <UnitTestResult testName="Wallpaper" outcome="NotExecuted"><Output><StdOut>Set DESKTOP_MANAGER_WALLPAPER_HEADLESS_CHROMIUM for the control fixture.</StdOut></Output></UnitTestResult>
</Results></TestRun>
'@
    $browserSkip = Read-TestRun $skippedTrx 'Windows'
    Assert-Contract 'Browser skips explain the entry script option' (
        $browserSkip.Outcome -eq 'Skipped' -and $browserSkip.Reason.Contains('-BrowserPath') -and
        !$browserSkip.Reason.Contains('DESKTOP_MANAGER_WALLPAPER_HEADLESS_CHROMIUM'))
    $pathTrx = Join-Path $fixture.FullName 'paths.trx'
    Write-NewTestFile $pathTrx @'
<TestRun><Results>
  <UnitTestResult testName="Missing" outcome="Failed"><Output><ErrorInfo><Message>Missing file 'C:\Users\Test Person\Private File.zip'.</Message></ErrorInfo></Output></UnitTestResult>
  <UnitTestResult testName="Denied" outcome="Failed"><Output><ErrorInfo><Message>Denied \\server\Shared Folder\Private Log.txt</Message></ErrorInfo></Output></UnitTestResult>
</Results></TestRun>
'@
    $redacted = @(Read-TestRun $pathTrx 'Example')
    Assert-Contract 'Do not expose the remainder of a path containing spaces' (
        ($redacted.Reason -join ',') -eq 'Missing file [redacted],Denied [redacted]')
    $windows.BindingPath = Join-Path $fixture.FullName 'binding.json'
    $windows.SaveBinding = $true
    Write-NewTestFile $windows.BindingPath 'original'
    $blocked = @(Invoke-HeadedChecks $ctx)
    Assert-Contract 'Original binding is never overwritten' ($blocked[0].Outcome -eq 'NotRun' -and
        [IO.File]::ReadAllText($windows.BindingPath) -eq 'original')
    $windows.SaveBinding = $false
    $windows.ManagerPid = $windows.ManagerHwnd = $windows.ChatGptPid = $windows.ChatGptHwnd = 0
    $bad = @(Invoke-HeadedChecks $ctx)
    Assert-Contract 'Invalid saved bindings fail closed' ($bad[0].Outcome -eq 'NotRun')
    $windows.BindingPath = Join-Path $fixture.FullName 'valid.json'
    $started = [DateTimeOffset]::Parse('2026-01-23T08:34:57.0753903+00:00')
    $pair = $request.Windows
    $pair.Manager.Started = $pair.ChatGpt.Started = $started
    $pair.Manager.Path = 'C:\Synthetic\ChatGPTDesktopManager.App.exe'
    $pair.ChatGpt.Path = 'C:\Synthetic\ChatGPT.exe'
    $pair.Manager.Version = $pair.ChatGpt.Version = '1.2.3'
    $pair.Manager.ImageHash = $pair.ChatGpt.ImageHash = 'AB' * 32
    $pair.Desktop = [guid]::NewGuid()
    $pair.Source = $ctx.Revision.Source
    $invalid = $pair.Clone()
    $invalid.Source = '0' * 64
    $windows.BindingPath = Join-Path $fixture.FullName 'stale.json'
    Write-NewTestFile $windows.BindingPath ($invalid | ConvertTo-Json -Depth 5)
    $stale = @(Invoke-HeadedChecks $ctx)
    Assert-Contract 'Reject source changes before invoking the probe' ($stale.Count -eq $WindowChecks.Count -and
        $stale[0].Reason -like 'Source changed*' -and (Get-TestSummary $stale).NotRun -eq $WindowChecks.Count)
    $invalid.Source = $ctx.Revision.Source
    $invalid.Manager = $pair.Manager.Clone()
    $invalid.Manager.ImageHash = 'Z' * 64
    $windows.BindingPath = Join-Path $fixture.FullName 'incomplete.json'
    Write-NewTestFile $windows.BindingPath ($invalid | ConvertTo-Json -Depth 5)
    $incomplete = @(Invoke-HeadedChecks $ctx)
    Assert-Contract 'Reject invalid identity data before invoking the probe' (
        (Get-TestSummary $incomplete).NotRun -eq $WindowChecks.Count)

    $ctx.Build = $fixture.FullName
    $helper = [IO.Directory]::CreateDirectory((Join-Path $ctx.Build 'bin/WindowProbe/release'))
    Write-NewTestFile (Join-Path $helper.FullName 'WindowProbe.dll') ''
    $windows.BindingPath = Join-Path $fixture.FullName 'saved.json'
    $windows.SaveBinding = $true
    $windows.ManagerPid = 32
    $windows.ManagerHwnd = 1234
    $windows.ChatGptPid = 45
    $windows.ChatGptHwnd = 5678
    # Simulate edits during the Headless phase of All, before the background probe is allowed to scroll.
    $staleContext = $ctx.Clone()
    $staleContext.Windows = $windows.Clone()
    $staleContext.Windows.ManagerScroll = $true
    $staleContext.Revision = @{ Source = '0' * 64; Commit = $ctx.Revision.Commit; Modified = $true
        Version = $ctx.Revision.Version; Harness = $ctx.Revision.Harness }
    $changed = @(Invoke-HeadedChecks $staleContext)
    Assert-Contract 'Revalidate the checkout before accessing a background window' (
        (Get-TestSummary $changed).NotRun -eq $WindowChecks.Count -and $changed[0].Reason -like '*changed*')
    $results = @(foreach ($check in $WindowChecks) { New-TestFinding $check 'NotRun' 'No live test.' })
    $results[0] = New-TestFinding $WindowChecks[0] 'Passed' '' 0 @{ Reuse = $false }
    $responseFixture = @{ Binding = $pair; Results = @($results[0]) }
    function Invoke-TestTool { @{ Text = $responseFixture | ConvertTo-Json -Depth 8; Code = 0 } }
    $partial = @(Invoke-HeadedChecks $ctx)
    Assert-Contract 'Incomplete probe results cannot pass or create a binding' (
        (Get-TestSummary $partial).Failed -eq 1 -and !(Test-Path -LiteralPath $windows.BindingPath))
    $responseFixture.Results = $results
    $saved = @(Invoke-HeadedChecks $ctx)
    Assert-Contract 'Save a complete verified pair exactly once' (
        (Get-TestSummary $saved).Passed -eq 1 -and (Test-Path -LiteralPath $windows.BindingPath))
    $windows.SaveBinding = $false
    $windows.ManagerPid = $windows.ManagerHwnd = $windows.ChatGptPid = $windows.ChatGptHwnd = 0
    $reused = Get-WindowRequest $ctx
    Assert-Contract 'Serialized window identities preserve exact start ticks' ($reused.Reuse -and
        ([DateTimeOffset]$reused.Windows.Manager.Started).UtcTicks -eq $started.UtcTicks -and
        $reused.Windows.ChatGpt.Hwnd -eq 5678)
    $windows.ManagerPid = 32
    $mixed = @(Invoke-HeadedChecks $ctx)
    Assert-Contract 'No mixing saved and supplied targets' ($mixed[0].Outcome -eq 'NotRun')

    $control = $ctx.Controls | Where-Object Id -eq 'StartButton'
    Add-FixtureObservations $ctx @{ Language = 'en-US'; Controls = @(@{ Id = 'StartButton'; LaidOut = $true })
        Exercised = @('StartButton') }
    Assert-Contract 'Private controls cannot imply live interaction' ($control.Result -eq 'ObservedInFixture' -and
        $control.Fixture[0].Exercised -and !$control.Observed -and
        ($ctx.Controls | Where-Object Id -eq 'ForceExitButton').Result -eq 'NotRun')
    Add-FixtureObservations $ctx @{ Language = 'zh-Hans'; Controls = @(
        @{ Id = 'StartButton'; LaidOut = $true }, @{ Id = 'ForceExitButton'; LaidOut = $false })
        Exercised = @() }
    $coverage = Get-ControlCoverage $ctx.Controls
    Assert-Contract 'Count controls once and distinguish hidden and exercised controls' (
        $coverage.Fixture -eq 2 -and $coverage.LaidOut -eq 1 -and $coverage.Exercised -eq 1 -and
        $coverage.Bound -eq 0 -and $coverage.Unobserved -eq ($ctx.Controls.Count - 2))

    # Use only synthetic files and a fake tool. No UI host or window provider runs here.
    $visual = @{ Root = $fixture.FullName; Build = $fixture.FullName; Scratch = $fixture.FullName
        Output = $fixture.FullName; Controls = @(Get-ControlInventory $root); Platform = 'x64'; VisualIdleSeconds = 1
        IsolatedVisual = $true; InstalledChatGpt = $false }
    $warnings = @(foreach ($theme in 'Light','Dark') {
        foreach ($width in 420,1160) {
            foreach ($status in 'Open','ClosureUnconfirmed') {
                @{ Theme = $theme; Width = $width; Status = $status }
            }
        }
    })
    $pages = @(foreach ($theme in 'Light','Dark') {
        foreach ($width in 420,680,1160) {
            foreach ($section in 'Install','Appearance','Settings','Diagnostics') {
                @{ Theme = $theme; Width = $width; Section = $section }
            }
        }
    })
    $syntheticLayout = @{ Language = 'zh-Hans'; Checks = $warnings; Pages = $pages
        Controls = @(foreach ($item in $visual.Controls) {
            if ($item.Id -notin 'ReinstallPackage','UninstallPackage') {
                @{ Id = $item.Id; Kind = $item.Kind; LaidOut = $true; Stage = 'Fixture' }
            }
        }); Exercised = @('StartButton') }
    $syntheticLayout.Controls += @(foreach ($page in $pages | Where-Object Section -eq 'Install') {
        foreach ($id in 'ReinstallPackage','UninstallPackage') {
            @{ Id = $id; Kind = 'Button'; Stage = "Install-$($page.Theme)-$($page.Width)"; LaidOut = $true }
        }
    })
    $syntheticLayout.Controls[-1].LaidOut = $false
    Assert-Contract 'Hidden maintenance actions cannot certify the installed layout' (
        !(Test-VisualLayout $syntheticLayout 'zh-Hans'))
    $syntheticLayout.Controls[-1].LaidOut = $true
    $partialLayout = $syntheticLayout.Clone()
    $partialLayout.Checks = @($warnings | Where-Object Status -eq 'Open')
    Assert-Contract 'A layout without the recovery warning cannot pass' (
        !(Test-VisualLayout $partialLayout 'zh-Hans'))
    $sequence = 0
    $syntheticActions = @{ Language = 'zh-Hans'; Actions = @(foreach ($entry in Get-ActionPatterns $visual.Controls) {
        foreach ($theme in 'Light','Dark') {
            $sequence++
            @{ Sequence = $sequence; Theme = $theme; Id = $entry.Id; Pattern = $entry.Pattern; Outcome = 'Verified'
                Clicks = 1; LumaRange = 120; HitTest = $true; X = 20; Y = 20; Width = 42; Height = 32; ElapsedMs = 0 }
        }
    }) }
    $syntheticActions.TrayCommands = @(foreach ($theme in 'Light','Dark') {
        foreach ($key in 'TrayOpen','ThemePause.Content','ThemeResume.Content','ThemeRestore.Content','TrayExit') {
            "$theme/$key"
        }
    })
    $syntheticLayout.Exercised = @($syntheticActions.Actions.Id | Where-Object { $_ -cin $visual.Controls.Id } | Sort-Object -Unique)
    Assert-Contract 'Exercised controls match the actual action identifiers' (
        Test-FixtureInventory $syntheticLayout $syntheticActions $visual.Controls)
    $partialLayout = $syntheticLayout.Clone()
    $partialLayout.Exercised = $syntheticLayout.Exercised + @('ManagerDigest')
    Assert-Contract 'An observation cannot count as an activation' (
        !(Test-FixtureInventory $partialLayout $syntheticActions $visual.Controls))
    $partialLayout = $syntheticLayout.Clone()
    $partialLayout.Controls = @($syntheticLayout.Controls | Where-Object Id -ne 'Feedback')
    $partialLayout.Controls += @{ Id = 'Feedback'; Kind = 'Grid'; LaidOut = $true }
    Assert-Contract 'An identically named layout cannot stand in for a message control' (
        !(Test-FixtureInventory $partialLayout $syntheticActions $visual.Controls))
    Assert-Contract 'Every XAML button and both dialog responses need two themed action records' (
        (Test-ControlActions $syntheticActions $visual.Controls 'zh-Hans') -and
        !(Test-ControlActions $syntheticActions $visual.Controls 'en-US'))
    foreach ($invalid in 'missing','duplicate','hit','clicks','disabled','missing-outcome','sequence','unexpected',
        'flat-label','no-paint','tray') {
        $bad = $syntheticActions.Clone()
        $bad.Actions = @($syntheticActions.Actions | ForEach-Object { $_.Clone() })
        $button = $bad.Actions | Where-Object Pattern -eq 'Invoke' | Select-Object -First 1
        switch ($invalid) {
            'missing' { $bad.Actions = $bad.Actions[0..($bad.Actions.Count-2)] }
            'duplicate' { $button.Theme = 'Dark' }
            'hit' { $button.HitTest = $false }
            'clicks' { $button.Clicks = 2 }
            'flat-label' { $button.LumaRange = 5 }
            'no-paint' { $button.Remove('LumaRange') }
            'tray' { $bad.TrayCommands = $bad.TrayCommands[0..8] }
            'disabled' { $button.Width = 0 }
            'missing-outcome' { $button.Remove('Outcome') }
            'sequence' { $button.Sequence = 0 }
            'unexpected' { $button.Id = 'UnexpectedControl' }
        }
        Assert-Contract "WinUI actions reject $invalid evidence" (!(Test-ControlActions $bad $visual.Controls 'zh-Hans'))
    }
    $buttons = @(Get-ThemeButtonIds)
    $themeCases = @{ scope = 'fixture'; ids = $buttons; plan = $buttons; cases = @(
        foreach ($mode in 'light','dark','system') {
            foreach ($palette in 'native','tidepool','iris','ember') {
                foreach ($value in $null,0,30,60,100) {
                    if ($null -eq $value -and $palette -eq 'native') { continue }
                    @{ mode = $mode; palette = $palette; transparency = $value; clicks = $buttons.Length }
                }
            }
        }
    ) }
    $inputs = @{ scope = 'fixture'; forcedColors = $true
        feedback = @(foreach ($mode in 'light','dark') {
            foreach ($palette in 'tidepool','iris','ember') {
                foreach ($id in 'send','history','general') { @{ mode = $mode; palette = $palette; id = $id } }
            }
        })
        captures = @(foreach ($mode in 'light','dark') {
            foreach ($route in 'file','changes','settings','manage') { "$mode-$route" }
        })
        runs = @(
        foreach ($case in $themeCases.cases | Where-Object { $_.mode -ne 'system' -and $_.transparency -in $null,30 }) {
            foreach ($width in 620,1080) {
                foreach ($method in 'Space','pointer') {
                    $sample = if ($width -eq 620) {
                        ($method -eq 'Space' -and $case.palette -eq 'ember' -and $null -eq $case.transparency) -or
                        ($method -eq 'pointer' -and $case.palette -eq 'iris' -and $null -ne $case.transparency)
                    } else {
                        ($method -eq 'Space' -and $case.palette -eq 'native') -or
                        ($method -eq 'pointer' -and $case.palette -eq 'tidepool' -and $null -eq $case.transparency)
                    }
                    @{ mode = $case.mode; palette = $case.palette; input = $method; viewport = $width
                        labels = @(if ($sample) { foreach ($button in $buttons) { @{ id = $button; range = 112 } } })
                        buttons = $buttons; paintChecks = $buttons.Length; wallpaper = $null -ne $case.transparency }
                }
            }
        }
    ) }
    Assert-Contract 'All synthetic buttons run in each declared browser input case' (
        (Test-ThemeClickMatrix $themeCases) -and (Test-WebViewInput $inputs))
    $invalidFeedback = $inputs.Clone()
    $invalidFeedback.feedback = $inputs.feedback.Clone()
    $invalidFeedback.feedback[0] = $inputs.feedback[1]
    Assert-Contract 'Every theme must retain native focus, hover and active feedback' (!(Test-WebViewInput $invalidFeedback))
    $invalidFeedback = $inputs.Clone()
    $invalidFeedback.captures = @($inputs.captures | Where-Object { $_ -ne 'dark-changes' })
    Assert-Contract 'Light and dark route captures are required' (!(Test-WebViewInput $invalidFeedback))
    $inputs.runs[0].paintChecks--
    Assert-Contract 'Each WebView2 click requires a production paint check' (!(Test-WebViewInput $inputs))
    $inputs.runs[0].paintChecks++
    $sampled = @($inputs.runs | Where-Object { $_.labels.Length })
    Assert-Contract 'All labels are sampled in four palettes in both modes' ($sampled.Count -eq 8)
    $labels = $sampled[0].labels
    $sampled[0].labels = @()
    Assert-Contract 'Missing rendered labels cannot pass on click counts alone' (!(Test-WebViewInput $inputs))
    $sampled[0].labels = $labels
    $labels[0].range = 0
    Assert-Contract 'A flat opaque cover fails the rendered button check' (!(Test-WebViewInput $inputs))
    $labels[0].range = 112
    $labels[0].id = $buttons[1]
    Assert-Contract 'Duplicate rendered labels cannot hide a missing control' (!(Test-WebViewInput $inputs))
    $labels[0].id = $buttons[0]
    Assert-Contract 'Complete rendered label evidence recovers' (Test-WebViewInput $inputs)
    $inputs.runs[0].buttons = $buttons.Clone()
    $inputs.runs[0].buttons[0] = $buttons[1]
    Assert-Contract 'Repeated input cannot replace a missing WebView2 button' (!(Test-WebViewInput $inputs))
    $inputs.runs[0].buttons = $buttons
    $inputs.runs[0].viewport = $inputs.runs[2].viewport
    Assert-Contract 'Both WebView2 viewport ranges are required' (!(Test-WebViewInput $inputs))
    $themeCases.cases[0].clicks = 0
    Assert-Contract 'Missing DOM activations fail even with a full list' (!(Test-ThemeClickMatrix $themeCases))
    $themeCases.cases[0].clicks = $buttons.Length
    $themeCases.cases[0].transparency = 30
    Assert-Contract 'Duplicate tint cases cannot replace another case' (!(Test-ThemeClickMatrix $themeCases))
    $themeCases.cases[0].transparency = 0
    $installed = @{ Language = 'en-US'; Family = 'OpenAI.Codex_2p2nqsd0c76g0'; Version = '26.1.2.3'
        Store = $true; Registered = $true; VersionDisplayed = $true; ProcessCheck = 'BlockedAndDismissed'
        Actions = @(foreach ($i in 0..3) {
            @{ Id = @('TidepoolPalette','StartButton','CloseForEnableButton','ThemeCloseForEnableTitle.CloseButton')[$i]
                Outcome = @('PreviewTidepool','RunningChatGPT','Open-ThemeCloseForEnableTitle','Dismiss')[$i]
                Sequence = $i + 1; Theme = 'Light'; HitTest = $true; Clicks = 1; LumaRange = 132
                Pattern = if ($i -eq 0) { 'SelectionItem' } else { 'Invoke' } }
        }) }
    Assert-Contract 'Verified registration and safe prompt dismissal are separate checks' (
        (@(Get-InstalledFindings $installed 'en-US' 0).Outcome -join ',') -eq 'Passed,Passed')
    $installed.Actions[-1].Outcome = 'Confirm'
    Assert-Contract 'A preflight never confirms an exit' (
        (@(Get-InstalledFindings $installed 'en-US' 0).Outcome -join ',') -eq 'Passed,Failed')
    $installed.ProcessCheck = 'NoVerifiedProcess'
    $installed.Actions = @()
    Assert-Contract 'Registration alone cannot prove a running ChatGPT' (
        (@(Get-InstalledFindings $installed 'en-US' 0).Outcome -join ',') -eq 'Passed,NotRun')
    foreach ($key in 'Store','VersionDisplayed','Family','Version','Language') {
        $bad = $installed.Clone()
        $bad[$key] = if ($key -eq 'Version') { '1.2.3.70000' } else { 'true' }
        Assert-Contract "Reject invalid installed package evidence for $key" (
            (@(Get-InstalledFindings $bad 'en-US' 0).Outcome -join ',') -eq 'Failed')
    }
    $installed.Registered = $false
    Assert-Contract 'An absent package never becomes a simulated pass' (
        (@(Get-InstalledFindings $installed 'en-US' 0).Outcome -join ',') -eq 'NotRun,NotRun')
    $startup = @(foreach ($mode in 'light','dark') {
        foreach ($palette in 'native','tidepool','iris','ember') {
            "$mode/$palette/image"
            if ($palette -ne 'native') { "$mode/$palette/gradient" }
        }
    })
    $styles = @{ family = $installed.Family; version = $installed.Version; verifiedPaint = $true
        baseHash = 'A' * 64; headerHash = 'B' * 64; startupHash = 'C' * 64; startupCases = $startup }
    Assert-Contract 'Installed styles require distinct verified sources' (Test-InstalledStyles $styles)
    $bad = $styles.Clone()
    $bad.Remove('startupHash')
    Assert-Contract 'The startup document hash is required' (!(Test-InstalledStyles $bad))
    $bad.startupHash = $styles.baseHash
    Assert-Contract 'CSS cannot stand in for the startup document' (!(Test-InstalledStyles $bad))
    $bad = $styles.Clone()
    $bad.startupCases = $startup[0..12]
    Assert-Contract 'Missing startup paint checks fail' (!(Test-InstalledStyles $bad))
    $bad.startupCases += $startup[0]
    Assert-Contract 'Repeated startup paint checks fail' (!(Test-InstalledStyles $bad))
    $styles.headerHash = $styles.baseHash
    Assert-Contract 'A repeated source cannot replace the installed header' (!(Test-InstalledStyles $styles))
    $styles.headerHash = 'B' * 64
    $styles.verifiedPaint = 'true'
    Assert-Contract 'Unverified installed colors cannot pass' (!(Test-InstalledStyles $styles))

    $png = [Convert]::FromBase64String('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jV1sAAAAASUVORK5CYII=')
    $captures = @(Get-VisualCaptures WebView)
    Assert-Contract 'Every WebView2 screenshot is required' (
        $captures.Count -eq 21 -and !(Test-VisualCaptures $fixture.FullName $captures))
    foreach ($capture in $captures) { [IO.File]::WriteAllBytes((Join-Path $fixture.FullName "$capture.png"), $png) }
    Assert-Contract 'PNG signatures and trailers are present' (Test-VisualCaptures $fixture.FullName $captures)
    [IO.File]::WriteAllBytes((Join-Path $fixture.FullName 'ember-light-settings.png'), $png[0..60])
    Assert-Contract 'Truncated route screenshots fail' (!(Test-VisualCaptures $fixture.FullName $captures))

    $privateResults = @(& {
        function Invoke-TestTool($Context, $Arguments) {
            if ($Arguments[0] -eq 'build') { return @{ Code = 0 } }
            if ($Arguments[2] -eq 'webview') { return @{ Code = 2 } }
            $json = if ($Arguments[2] -eq 'en-US') { '{"Language":' } else { $syntheticLayout | ConvertTo-Json -Depth 5 }
            Write-NewTestFile (Join-Path $Arguments[4] 'layout.json') $json
            Write-NewTestFile (Join-Path $Arguments[4] 'theme-clicks.json') ($syntheticActions | ConvertTo-Json -Depth 5)
            foreach ($name in Get-VisualCaptures Manager) {
                [IO.File]::WriteAllBytes((Join-Path $Arguments[4] "$name.png"), $png)
            }
            @{ Code = 0 }
        }
        Invoke-VisualChecks $visual
    })
    Assert-Contract 'A malformed English layout cannot erase the Chinese result' (
        ($privateResults.Outcome -join ',') -eq 'Skipped,Failed,Passed' -and
        $privateResults[2].Data.Language -eq 'zh-Hans' -and
        ($visual.Controls | Where-Object Id -eq 'StartButton').Fixture.Count -eq 1)
    $partialLayout = $syntheticLayout.Clone()
    $partialLayout.Pages = @($pages | Where-Object Width -ne 680)
    Assert-Contract 'A previous layout without intermediate widths cannot pass' (
        !(Test-VisualLayout $partialLayout 'zh-Hans'))
    $partialLayout = $syntheticLayout.Clone()
    $partialLayout.Checks = $warnings.Clone()
    $partialLayout.Checks[-1] = $warnings[1]
    Assert-Contract 'Duplicate warning observations cannot replace a missing theme and width' (
        !(Test-VisualLayout $partialLayout 'zh-Hans'))

    $ctx.Output = $fixture.FullName
    $ctx.BrowserVersion = '100'
    $ctx.Baseline = [IO.Directory]::CreateDirectory((Join-Path $fixture.FullName 'baseline')).FullName
    $baseline = @{ browser = '100'; fixture = 'A' * 64; scope = 'test'; data = @{
        elements = 1200; viewport = @(1200, 700); states = @{ applied = @{
            scroll = @{frame = @{p95Ms = 17} }
        } }; slider = @{meanMs = 3}; applyMs = 10; recheckMs = 20 } }
    foreach ($name in 'switch','conversation','history','settings','sidebar') {
        $baseline.data.states.applied[$name] = @{sync = @{meanMs = 4} }
    }
    Write-NewTestFile (Join-Path $ctx.Baseline 'wallpaper.json') ($baseline | ConvertTo-Json -Depth 8)
    $baseline.data.states.applied.switch.sync.meanMs = 9
    $baseline.data.slider.meanMs = 4.9
    Write-NewTestFile (Join-Path $ctx.Output 'wallpaper.json') ($baseline | ConvertTo-Json -Depth 8)
    $comparison = @(Compare-WallpaperTiming $ctx)
    Assert-Contract 'Timing regressions fail the run and small fluctuations do not' (
        ($comparison | Where-Object Outcome -eq 'Failed').Name -eq 'Synthetic switch timing' -and
        (Get-TestExitCode (Get-TestSummary $comparison)) -eq 1)
    $wrapped = $ctx.Clone()
    $wrapped.Baseline = [IO.Directory]::CreateDirectory((Join-Path $fixture.FullName 'array-root')).FullName
    $raw = [IO.File]::ReadAllText((Join-Path $ctx.Baseline 'wallpaper.json'))
    Write-NewTestFile (Join-Path $wrapped.Baseline 'wallpaper.json') "[$raw]"
    $comparison = @(Compare-WallpaperTiming $wrapped)
    Assert-Contract 'A single-item JSON array is not a timing record' (
        $comparison.Count -eq 1 -and $comparison[0].Outcome -eq 'Skipped')
    foreach ($field in 'fixture','scope','elements','viewport') {
        $wrong = $ctx.Clone()
        $wrong.Baseline = [IO.Directory]::CreateDirectory((Join-Path $fixture.FullName "invalid-$field")).FullName
        $invalid = Read-TestMetric $ctx.Baseline 'wallpaper'
        switch ($field) {
            'fixture' { $invalid.fixture = @('other', $invalid.fixture) }
            'scope' { $invalid.scope = $true }
            'elements' { $invalid.data.elements = @(1, $invalid.data.elements) }
            'viewport' { $invalid.data.viewport = @('1200', '700') }
        }
        Write-NewTestFile (Join-Path $wrong.Baseline 'wallpaper.json') ($invalid | ConvertTo-Json -Depth 8)
        $comparison = @(Compare-WallpaperTiming $wrong)
        Assert-Contract "Malformed $field cannot match a timing baseline by type conversion" (
            $comparison.Count -eq 1 -and $comparison[0].Outcome -eq 'Skipped')
    }
    $wrong = $ctx.Clone()
    $wrong.Baseline = [IO.Directory]::CreateDirectory((Join-Path $fixture.FullName 'array-times')).FullName
    $invalid = Read-TestMetric $ctx.Baseline 'wallpaper'
    $invalid.data.applyMs = @($invalid.data.applyMs)
    $invalid.data.states.applied.scroll.frame = @($invalid.data.states.applied.scroll.frame)
    Write-NewTestFile (Join-Path $wrong.Baseline 'wallpaper.json') ($invalid | ConvertTo-Json -Depth 8)
    $comparison = @(Compare-WallpaperTiming $wrong)
    $omitted = @($comparison | Where-Object Outcome -eq 'Skipped' | ForEach-Object Name)
    Assert-Contract 'Single-element arrays cannot replace scalar timings or nested records' (
        $omitted.Count -eq 2 -and 'Synthetic scroll timing' -in $omitted -and
        'Synthetic apply timing' -in $omitted -and $comparison.Count -eq 9)
    $updated = $ctx.Clone()
    $updated.BrowserVersion = '99'
    $updated.Output = [IO.Directory]::CreateDirectory((Join-Path $fixture.FullName 'updated')).FullName
    $measurement = Read-TestMetric $ctx.Output 'wallpaper'
    $measurement.data.resumeMs = 6
    $measurement.data.sliderDecodes = $measurement.data.navigationWrites = 0
    $row = $measurement.data.states.applied
    $row.scroll.fps = 60
    $row.scroll.estimatedMissed60Hz = 0
    $row.switch.frame = @{ maxMs = 18 }
    foreach ($state in 'plain','paused','resumed','restored') { $measurement.data.states[$state] = $row }
    Write-NewTestFile (Join-Path $updated.Output 'wallpaper.json') ($measurement | ConvertTo-Json -Depth 8)
    $comparison = @(Compare-WallpaperTiming $updated)
    Assert-Contract 'Browser replacement during the run invalidates matching raw timings' (
        $comparison.Count -eq 1 -and $comparison[0].Outcome -eq 'Skipped')
    $phase = [pscustomobject]@{ Mode = 'Headless'; Summary = Get-TestSummary @($pass,$skipped)
        Seconds = 1; Tests = @($pass,$skipped) }
    $code = & {
        function Invoke-TestTool { @{ Text = 'test SDK' } }
        Write-TestReport $updated 'Headless' @($phase) ([DateTimeOffset]::UtcNow) 6>$null
    }
    $report = Read-TestMetric $updated.Output 'report'
    Assert-Contract 'A changed browser fails the report and preserves independent results' (
        $code -eq 1 -and $report.Summary.Failed -eq 1 -and $report.Summary.Passed -eq 1 -and
        $report.Environment.Browser -ceq '99' -and !$report.Performance.Wallpaper -and
        ($report.Phases[0].Tests | Where-Object Outcome -eq 'Failed').Reason -like '*browser version*')
    $retry = $ctx.Clone()
    $retry.Baseline = $updated.Output
    $comparison = @(Compare-WallpaperTiming $retry)
    Assert-Contract 'A browser update cannot turn rejected measurements into a passing baseline on retry' (
        $comparison.Count -eq 1 -and $comparison[0].Outcome -eq 'Skipped')

    # Default runs have no comparison baseline. Verify the measurements in the report itself.
    $paletteRecord = Read-TestMetric $updated.Output 'wallpaper'
    $paletteRecord.palette = 'tidepool'
    foreach ($key in 'sliderDecodes','navigationWrites','remainingSheets','remainingRows') { $paletteRecord.data[$key] = 0 }
    $paletteRecord.data.restored = $true
    Assert-Contract 'Palette workload requires the navigation and restoration checks' (
        (Test-HeadlessMetric 'palette-workload' $paletteRecord))
    $paletteRecord.data.sliderDecodes = 1
    Assert-Contract 'Palette slider decoding fails the evidence gate' (!(Test-HeadlessMetric 'palette-workload' $paletteRecord))
    $paletteRecord.data.sliderDecodes = 0
    function Write-ThemeMeasurements([string] $directory, [string] $browser) {
        Write-NewTestFile (Join-Path $directory 'theme-clicks.json') ($themeCases | ConvertTo-Json -Depth 6)
        $record = $paletteRecord.Clone()
        $record.browser = $browser
        Write-NewTestFile (Join-Path $directory 'palette-workload.json') ($record | ConvertTo-Json -Depth 8)
    }
    $managerRecord = @{ scope = 'fixture'; before = @{ cpuMs = 1 }; after = @{ cpuMs = 3 }
        importMs = 1; saveMs = 2; previewMs = @(0,2); validatedLoadMs = @(3)
        request = @{ length = 300; capacity = 400; buildMs = @(1); allocatedBytes = @(500); tintLength = 80 } } |
        ConvertTo-Json -Depth 4
    foreach ($case in 'valid','timings','array-version','missing-version','unobserved-version','fixture','viewport',
        'controls-empty','controls-name','controls-case','manager-scope','manager-only-scope','manager-preview',
        'manager-request','manager-null','manager-array','manager-negative','manager-save','manager-boolean') {
        $standalone = $ctx.Clone()
        $standalone.Baseline = $null
        $standalone.Output = [IO.Directory]::CreateDirectory((Join-Path $fixture.FullName "report-$case")).FullName
        $wallpaper = Read-TestMetric $updated.Output 'wallpaper'
        $surfaces = @{ scope = 'fixture'; cases = @(@{ theme = 'light'; transparency = 0; surfacePercent = 100 }); structure = @('main')
            protectedSurfaces = @('dialog'); glass = @('header'); idleControls = @('button'); controlStates = @('hover') }
        $workload = $managerRecord | ConvertFrom-Json -AsHashtable
        switch ($case) {
            'timings' {
                $wallpaper.data.applyMs = 'invalid-apply'
                $wallpaper.data.Remove('recheckMs')
                $wallpaper.data.states.applied.switch.sync.meanMs = @(1678912)
                $wallpaper.data.states.applied.sidebar.sync.meanMs = @(7)
                $wallpaper.data.slider.meanMs = 0
            }
            'array-version' { $wallpaper.browser = @($wallpaper.browser) }
            'missing-version' { $standalone.BrowserVersion = $wallpaper.browser = $null }
            'unobserved-version' { $standalone.BrowserVersion = $null }
            'fixture' { $wallpaper.fixture = '' }
            'viewport' { $wallpaper.data.viewport = @(1200) }
            'controls-empty' { $surfaces.cases = @() }
            'controls-name' { $surfaces.controlStates = @($false) }
            'controls-case' { $surfaces.cases = @(@{}) }
            'manager-scope' { $workload.Remove('scope') }
            'manager-only-scope' { $workload = @{ scope = 'fixture' } }
            'manager-preview' { $workload.previewMs = @() }
            'manager-request' { $workload.request.buildMs = @() }
            'manager-null' { $workload.previewMs = @($null) }
            'manager-array' { $workload.validatedLoadMs = ,(@(4)) }
            'manager-negative' { $workload.request.buildMs = @(-2) }
            'manager-save' { $workload.Remove('saveMs') }
            'manager-boolean' { $workload.request.allocatedBytes = @($false) }
        }
        Write-NewTestFile (Join-Path $standalone.Output 'wallpaper.json') ($wallpaper | ConvertTo-Json -Depth 8)
        Write-NewTestFile (Join-Path $standalone.Output 'wallpaper-controls.json') ($surfaces | ConvertTo-Json -Depth 4)
        Write-NewTestFile (Join-Path $standalone.Output 'manager-workload.json') ($workload | ConvertTo-Json -Depth 4)
        Write-ThemeMeasurements $standalone.Output $standalone.BrowserVersion
        $phase = [pscustomobject]@{ Mode = 'Headless'; Summary = Get-TestSummary @($pass); Seconds = 1; Tests = @($pass) }
        $code = & {
            function Invoke-TestTool { @{ Text = 'test SDK' } }
            Write-TestReport $standalone 'Headless' @($phase) ([DateTimeOffset]::UtcNow) 6>$null
        }
        $report = Read-TestMetric $standalone.Output 'report'
        if ($case -eq 'timings') {
            $omitted = @($report.Phases[0].Tests | Where-Object Outcome -eq 'Skipped' | ForEach-Object Name)
            $summary = [IO.File]::ReadAllText((Join-Path $standalone.Output 'report.md'))
            Assert-Contract 'Standalone reports flag only invalid timings and preserve valid zero measurements' (
                $code -eq 2 -and $report.Summary.Skipped -eq 4 -and $report.Summary.Passed -eq 1 -and
                'Synthetic apply timing' -in $omitted -and 'Synthetic sidebar timing' -in $omitted -and
                'Synthetic switch timing' -in $omitted -and 'Synthetic recheck timing' -in $omitted -and
                $report.Performance.Wallpaper.data.slider.meanMs -eq 0 -and $summary -match 'Mean tint 0 ms' -and
                $summary -notmatch 'invalid-apply|1678912')
            continue
        }
        $failures = [int]($case -ne 'valid')
        if ($case -in 'missing-version','unobserved-version') { $failures++ }
        Assert-Contract "Standalone report validates $case evidence and keeps independent measurements" (
            $code -eq [int]($failures -gt 0) -and $report.Summary.Failed -eq $failures -and $report.Summary.Passed -eq 1 -and
            (!!$report.Performance.Wallpaper) -eq ($case -eq 'valid' -or $case -match '^(controls|manager)-') -and
            (!!$report.SyntheticSurfaces) -eq ($case -notlike 'controls-*') -and
            (!!$report.Performance.ManagerWorkload) -eq ($case -notlike 'manager-*'))
    }

    $other = @{ Environment = @{ Browser = $ctx.BrowserVersion }; ExitCode = 2
        Performance = @{ Wallpaper = Read-TestMetric $ctx.Baseline 'wallpaper' } }
    Write-NewTestFile (Join-Path $ctx.Baseline 'report.json') ($other | ConvertTo-Json -Depth 12)
    $comparison = @(Compare-WallpaperTiming $ctx)
    Assert-Contract 'An unrelated skip leaves a valid recorded workload comparable' (
        $comparison.Count -eq 9 -and (Get-TestSummary $comparison).Passed -eq 8 -and
        ($comparison | Where-Object Outcome -eq 'Failed').Name -eq 'Synthetic switch timing')
    $mixed = $ctx.Clone()
    $mixed.Baseline = [IO.Directory]::CreateDirectory((Join-Path $fixture.FullName 'mixed')).FullName
    $raw = Read-TestMetric $ctx.Baseline 'wallpaper'
    $raw.data.states.applied.switch.sync.meanMs = 10
    $recorded = Read-TestMetric $ctx.Baseline 'report'
    $recorded.Performance.Wallpaper.data.applyMs = @(10)
    Write-NewTestFile (Join-Path $mixed.Baseline 'wallpaper.json') ($raw | ConvertTo-Json -Depth 10)
    Write-NewTestFile (Join-Path $mixed.Baseline 'report.json') ($recorded | ConvertTo-Json -Depth 12)
    $comparison = @(Compare-WallpaperTiming $mixed)
    $omitted = @($comparison | Where-Object Outcome -eq 'Skipped' | ForEach-Object Name)
    Assert-Contract 'Only scalar baseline timings matching the report can pass' (
        $omitted.Count -eq 2 -and 'Synthetic switch timing' -in $omitted -and
        'Synthetic apply timing' -in $omitted -and (Get-TestSummary $comparison).Passed -eq 7)
    foreach ($name in 'Source stability','Test suite stability','Independent test') {
        $unstable = $ctx.Clone()
        $unstable.Baseline = [IO.Directory]::CreateDirectory((Join-Path $fixture.FullName $name)).FullName
        $check = New-TestFinding $name 'Failed' 'Synthetic failure.'
        $recorded = Read-TestMetric $ctx.Baseline 'report'
        $recorded.Phases = @(@{ Mode = 'Headless'; Tests = @($check) })
        $recorded.ExitCode = 1
        Write-NewTestFile (Join-Path $unstable.Baseline 'wallpaper.json') (
            $recorded.Performance.Wallpaper | ConvertTo-Json -Depth 10)
        Write-NewTestFile (Join-Path $unstable.Baseline 'report.json') ($recorded | ConvertTo-Json -Depth 12)
        $priorRun = @(Compare-WallpaperTiming $unstable)
        $thisRun = @(Compare-WallpaperTiming $ctx @($check))
        if ($name -eq 'Independent test') {
            Assert-Contract 'Unrelated failures do not hide timing regressions' (
                (Get-TestSummary $priorRun).Failed -eq 1 -and (Get-TestSummary $thisRun).Failed -eq 1)
        } else {
            Assert-Contract "A failed $name check prevents comparison in either run" (
                $priorRun.Count -eq 1 -and $priorRun[0].Outcome -eq 'Skipped' -and
                $thisRun.Count -eq 1 -and $thisRun[0].Outcome -eq 'Skipped')
        }
    }
    $ctx.Baseline = [IO.Directory]::CreateDirectory((Join-Path $fixture.FullName 'other')).FullName
    $baseline.fixture = 'B' * 64
    Write-NewTestFile (Join-Path $ctx.Baseline 'wallpaper.json') ($baseline | ConvertTo-Json -Depth 8)
    Assert-Contract 'A different workload cannot be a valid baseline' ((Compare-WallpaperTiming $ctx).Outcome -eq 'Skipped')
    $ctx.Baseline = [IO.Directory]::CreateDirectory((Join-Path $fixture.FullName 'missing')).FullName
    $baseline.fixture = 'A' * 64
    $baseline.data.states.applied.Remove('switch')
    $baseline.data.applyMs = 'unknown'
    Write-NewTestFile (Join-Path $ctx.Baseline 'wallpaper.json') ($baseline | ConvertTo-Json -Depth 8)
    $comparison = @(Compare-WallpaperTiming $ctx)
    Assert-Contract 'Missing and nonnumeric timings cannot be passing measurements' (
        (Get-TestSummary $comparison).Skipped -eq 2 -and (Get-TestExitCode (Get-TestSummary $comparison)) -eq 2)

    $broken = $ctx.Clone()
    $broken.Output = [IO.Directory]::CreateDirectory((Join-Path $fixture.FullName 'interrupted')).FullName
    $broken.Browser = Join-Path $broken.Output 'missing/chrome.exe'
    $broken.BrowserVersion = '123.4.5.6'
    $broken.Platform = 'x64'
    Write-NewTestFile (Join-Path $broken.Output 'wallpaper.json') '{"data":'
    Write-NewTestFile (Join-Path $broken.Output 'wallpaper-controls.json') '{}'
    Write-NewTestFile (Join-Path $broken.Output 'manager-workload.json') $managerRecord
    Write-ThemeMeasurements $broken.Output $broken.BrowserVersion
    $phase = [pscustomobject]@{ Mode = 'Headless'; Summary = Get-TestSummary @($pass); Seconds = 1; Tests = @($pass) }
    $code = & {
        function Invoke-TestTool { @{ Text = 'test SDK' } }
        Write-TestReport $broken 'Headless' @($phase) ([DateTimeOffset]::UtcNow) 6>$null
    }
    $report = Read-TestMetric $broken.Output 'report'
    Assert-Contract 'A browser update cannot erase the report or replace the selected version' (
        $report.Environment.Browser -eq $broken.BrowserVersion -and
        $report.Environment.Values -notcontains $broken.Browser)
    Assert-Contract 'Interrupted measurements fail the run and preserve other evidence' (
        $code -eq 1 -and $report.ExitCode -eq 1 -and $report.Summary.Failed -eq 2 -and
        $report.Phases[0].Summary.Failed -eq 2 -and $report.Summary.Passed -eq 1 -and
        $report.Performance.ManagerWorkload.scope -eq 'fixture' -and
        [IO.File]::Exists((Join-Path $broken.Output 'report.md')))
    foreach ($available in $true, $false) {
        $missingMetrics = $broken.Clone()
        $missingMetrics.Output = [IO.Directory]::CreateDirectory((Join-Path $fixture.FullName "absent-$available")).FullName
        if (!$available) {
            Write-NewTestFile (Join-Path $missingMetrics.Output 'manager-workload.json') $managerRecord
        }
        $checks = if ($available) { $pass } else { $pass; $browserSkip }
        $phase = [pscustomobject]@{ Mode = 'Headless'; Summary = Get-TestSummary @($checks); Seconds = 1; Tests = @($checks) }
        $code = & {
            function Invoke-TestTool { @{ Text = 'test SDK' } }
            Write-TestReport $missingMetrics 'Headless' @($phase) ([DateTimeOffset]::UtcNow) 6>$null
        }
        $report = Read-TestMetric $missingMetrics.Output 'report'
        if ($available) {
            Assert-Contract 'A successful suite must produce its five measurements' (
                $code -eq 1 -and $report.Summary.Failed -eq 5 -and $report.Summary.Passed -eq 1)
        } else {
            Assert-Contract 'Missing browser measurements do not turn skips into failures' (
                $code -eq 2 -and $report.Summary.Skipped -eq 1 -and !$report.Summary.Failed)
        }
    }
}
finally {
    $item = (Resolve-Path -LiteralPath $fixture.FullName).ProviderPath
    if ($item -eq $fixture.FullName -and [IO.Path]::GetDirectoryName($item) -eq [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetTempPath()) -and
        [IO.Path]::GetFileName($item).StartsWith('cdm-contract-')) {
        Remove-Item -Recurse -Force -LiteralPath $item
    }
}
