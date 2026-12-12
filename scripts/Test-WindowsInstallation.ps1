[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string] $Installer,
    [Parameter(Mandatory)]
    [ValidateSet('x64', 'ARM64')]
    [string] $Architecture,
    [string] $PreviousInstaller,
    [string] $ScreenshotDirectory,
    [switch] $VerifyUpdatePolicy,
    [switch] $ExpectDarkChinese
)

$ErrorActionPreference = 'Stop'
$hostArchitecture = [Runtime.InteropServices.RuntimeInformation]::OSArchitecture
if ($hostArchitecture.ToString() -ne $Architecture) {
    throw "Expected a native $Architecture runner. Found $hostArchitecture."
}
$setup = Get-Item -LiteralPath $Installer
$checksum = (Get-FileHash -LiteralPath $setup.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
if ("$checksum  $($setup.Name)" -cnotin (Get-Content -LiteralPath (Join-Path $setup.DirectoryName 'SHA256SUMS.txt'))) {
    throw 'Setup does not match the delivery checksum.'
}
$firstSetup = $setup
if ($PreviousInstaller) {
    $firstSetup = Get-Item -LiteralPath $PreviousInstaller
    if ($firstSetup.VersionInfo.FileVersionRaw -ge $setup.VersionInfo.FileVersionRaw) {
        throw 'The previous installer must have a lower file version than the candidate.'
    }
}
$program = Join-Path ([Environment]::GetFolderPath('ProgramFiles')) 'ChatGPT Desktop Manager'
$exe = Join-Path $program 'ChatGPTDesktopManager.App.exe'
$registration = 'HKLM:\Software\ChatGPTDesktopManager'
$protocol = 'HKLM:\Software\Classes\dreamskin\shell\open\command'
$shortcut = Join-Path ([Environment]::GetFolderPath('CommonPrograms')) 'ChatGPT Desktop Manager/ChatGPT Desktop Manager.lnk'
$dataDirectory = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'ChatGPTDesktopManager'
foreach ($entry in @($program, $registration, $protocol, $shortcut, $dataDirectory)) {
    if (Test-Path -LiteralPath $entry) { throw 'This installer test requires a clean Windows test machine.' }
}
$packageFamilies = powershell.exe -NoProfile -NonInteractive -Command (
    'Get-AppxPackage -Name OpenAI.Codex -PackageTypeFilter Main -ErrorAction Stop | ' +
    'Select-Object -ExpandProperty PackageFamilyName')
if ($LASTEXITCODE -ne 0 -or $packageFamilies -ccontains 'OpenAI.Codex_2p2nqsd0c76g0') {
    throw 'The installer test requires a Windows test user without ChatGPT installed.'
}
$preferencesPath = Join-Path $dataDirectory 'updates.json'
$themePath = Join-Path $dataDirectory 'Themes/fixture.zip'

$arguments = @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART')
$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
try { $sid = $identity.User.Value }
finally { $identity.Dispose() }
$ownedTask = "ChatGPTDesktopManager-$sid"
$otherSid = if ($sid -eq 'S-1-5-18') { 'S-1-5-19' } else { 'S-1-5-18' }
$foreignTask = "ChatGPTDesktopManager-$otherSid"
$existingTasks = @(Get-ScheduledTask | Where-Object TaskPath -eq '\').TaskName
if ($ownedTask -in $existingTasks -or $foreignTask -in $existingTasks) {
    throw 'This installer test requires unused fixture task names.'
}
$createdTasks = [Collections.Generic.List[string]]::new()

function Assert-InstalledManager([version] $Version) {
    if ((Get-ItemPropertyValue -LiteralPath $registration -Name InstallPath) -ne $program) {
        throw 'Setup registered an incorrect install path.'
    }
    $app = Get-Item -LiteralPath $exe
    if ($app.VersionInfo.FileVersionRaw -ne $Version) {
        throw "Expected installed version $Version. Found $($app.VersionInfo.FileVersionRaw)."
    }
    $expectedMachine = @{ x64 = 0x8664; ARM64 = 0xaa64 }[$Architecture]
    $binary = [IO.BinaryReader]::new([IO.File]::OpenRead($exe))
    try {
        $binary.BaseStream.Position = 0x3c
        $peOffset = $binary.ReadInt32()
        $binary.BaseStream.Position = $peOffset
        if ($binary.ReadUInt32() -ne 0x4550 -or $binary.ReadUInt16() -ne $expectedMachine) {
            throw "Setup did not install the native $Architecture executable."
        }
    }
    finally {
        $binary.Dispose()
    }
    if (!(Test-Path -LiteralPath $shortcut -PathType Leaf)) { throw 'Setup did not create the Start shortcut.' }
    if ((Get-Item -LiteralPath $protocol).GetValue('') -ne ('"' + $exe + '" "----ms-protocol:%1"')) {
        throw 'Setup did not register the expected protocol command.'
    }
}

function Assert-PreservedData([string] $Operation) {
    foreach ($entry in $savedData.GetEnumerator()) {
        if ((Get-FileHash -LiteralPath $entry.Key -Algorithm SHA256).Hash -ne $entry.Value) {
            throw "$Operation changed manager data at $($entry.Key)."
        }
    }
}

try {
    $install = Start-Process -FilePath $firstSetup.FullName -ArgumentList $arguments -Wait -PassThru -WindowStyle Hidden
    if ($install.ExitCode -ne 0) { throw "Setup exit code $($install.ExitCode)." }
    Assert-InstalledManager $firstSetup.VersionInfo.FileVersionRaw
    $probe = Start-Process -FilePath $exe -ArgumentList '--scheduled-chatgpt-update' -Wait -PassThru -WindowStyle Hidden
    if ($probe.ExitCode -ne 0) { throw "The installed app could not start in its default update mode ($($probe.ExitCode))." }

    $preferences = @{
        Downloads = @{ CacheDirectory = Join-Path $dataDirectory 'Downloads'; ResumeAfterRestart = $false }
        ChatGptMode = 1
    }
    $preferences | ConvertTo-Json | Set-Content -LiteralPath $preferencesPath -Encoding utf8
    [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($themePath)) | Out-Null
    $theme = [IO.Compression.ZipFile]::Open($themePath, [IO.Compression.ZipArchiveMode]::Create)
    try {
        $writer = [IO.StreamWriter]::new($theme.CreateEntry('manifest.json').Open())
        try { $writer.Write('{"schemaVersion":1,"id":"fixture","name":"Fixture","css":"","wallpaper":null}') }
        finally { $writer.Dispose() }
    }
    finally { $theme.Dispose() }
    $savedData = @{}
    foreach ($path in $preferencesPath, $themePath) {
        $savedData[$path] = (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash
    }

    # Hold the installed app's mutex until Setup confirms it is ready for the handoff.
    $token = [Guid]::NewGuid().ToString('N')
    $lifetime = [Threading.Mutex]::new($false, 'ChatGPTDesktopManager.IsRunning')
    try {
        $updateArguments = $arguments + @('/NOCLOSEAPPLICATIONS', "/ManagerUpdate=$token")
        $reinstall = Start-Process -FilePath $setup.FullName -ArgumentList $updateArguments -PassThru -WindowStyle Hidden
        $ready = $null
        $wait = [Diagnostics.Stopwatch]::StartNew()
        while (![Threading.Mutex]::TryOpenExisting("ChatGPTDesktopManager.Update.$token", [ref] $ready)) {
            if ($reinstall.HasExited -or $wait.Elapsed.TotalSeconds -gt 60) { throw 'Setup failed to signal readiness.' }
            Start-Sleep -Milliseconds 100
        }
        $ready.Dispose()
        if ($reinstall.HasExited) { throw 'Setup exited before the running manager could close.' }
    }
    finally { $lifetime.Dispose() }
    if (!$reinstall.WaitForExit(120000)) { throw 'Setup did not finish after the manager closed.' }
    if ($reinstall.ExitCode -ne 0) { throw "Second Setup exit code $($reinstall.ExitCode)." }
    $wait = [Diagnostics.Stopwatch]::StartNew()
    do {
        Start-Sleep -Milliseconds 250
        $restarted = Get-Process -Name 'ChatGPTDesktopManager.App' -ErrorAction SilentlyContinue |
            Where-Object { $_.Path -eq $exe -and $_.MainWindowHandle -ne [IntPtr]::Zero } | Select-Object -First 1
    } until ($restarted -or $wait.Elapsed.TotalSeconds -gt 30)
    if (!$restarted) { throw 'The updated manager did not reopen.' }
    if (!$restarted.CloseMainWindow() -or !$restarted.WaitForExit(15000)) { throw 'The updated manager did not close.' }
    'Setup waited for the manager and reopened the installed application.'
    Assert-InstalledManager $setup.VersionInfo.FileVersionRaw
    foreach ($iconFile in 'AppIcon.ico', 'AppIcon.png') {
        if (!(Test-Path -LiteralPath (Join-Path $program "Assets/$iconFile") -PathType Leaf)) {
            throw "The installed manager is missing $iconFile."
        }
    }
    Assert-PreservedData 'Second installation'
    'The second installation preserved preferences and the theme archive byte for byte.'
    if ($PreviousInstaller) {
        "Upgraded the native $Architecture manager from $($firstSetup.VersionInfo.FileVersionRaw) to $($setup.VersionInfo.FileVersionRaw)."
    }

    $principal = New-ScheduledTaskPrincipal -UserId $sid -LogonType Interactive -RunLevel Limited
    $action = New-ScheduledTaskAction -Execute $exe -Argument '--scheduled-chatgpt-update'
    $dailyTrigger = New-ScheduledTaskTrigger -Daily -At (Get-Date).Date.AddDays(1).AddHours(12)
    $dailyTrigger.Enabled = $false
    foreach ($name in $ownedTask, $foreignTask) {
        $settings = New-ScheduledTaskSettingsSet -Disable:($name -eq $foreignTask) -DisallowDemandStart
        $taskOptions = @{ TaskName = $name; TaskPath = '\'; Action = $action; Principal = $principal; Settings = $settings }
        if ($name -eq $ownedTask) { $taskOptions.Trigger = $dailyTrigger }
        Register-ScheduledTask @taskOptions | Out-Null
        $createdTasks.Add($name)
    }
    $task = Get-ScheduledTask -TaskName $ownedTask -TaskPath '\'
    if (!$task.Settings.Enabled -or @($task.Triggers).Count -ne 1 -or $task.Triggers[0].Enabled) {
        throw 'The manager fixture must be enabled with one disabled trigger.'
    }
    $windowOptions = @{
        Executable = $exe
        ExpectInactiveDailySchedule = $true
        ScreenshotDirectory = $ScreenshotDirectory
        VerifyUpdatePolicy = $VerifyUpdatePolicy
    }
    if ($ExpectDarkChinese) {
        $windowOptions.ExpectedLanguage = 'zh-Hans'
        $windowOptions.ExpectDarkAppearance = $true
    }
    & (Join-Path $PSScriptRoot 'Test-ManagerWindow.ps1') @windowOptions

    $repaired = Get-ScheduledTask -TaskName $ownedTask -TaskPath '\'
    if (!$repaired.Settings.Enabled -or !$repaired.Settings.AllowDemandStart -or
        @($repaired.Triggers).Count -ne 1 -or !$repaired.Triggers[0].Enabled -or $repaired.Triggers[0].DaysInterval -ne 1 -or
        @($repaired.Actions).Count -ne 1 -or $repaired.Actions[0].Execute -ne $exe -or
        $repaired.Actions[0].Arguments -cne '--scheduled-chatgpt-update' -or
        $repaired.Principal.UserId -ne $task.Principal.UserId -or $repaired.Principal.LogonType -ne 'Interactive' -or
        $repaired.Principal.RunLevel -ne 'Limited') {
        throw 'Saving the schedule did not restore the enabled daily task for the same user.'
    }
    $saved = Get-Content -LiteralPath $preferencesPath -Raw | ConvertFrom-Json
    if ($saved.ChatGptMode -ne $preferences.ChatGptMode -or
        $saved.Downloads.CacheDirectory -ne $preferences.Downloads.CacheDirectory -or
        $saved.Downloads.ResumeAfterRestart -ne $preferences.Downloads.ResumeAfterRestart) {
        throw 'Repair changed the saved update mode or download settings.'
    }
    $savedData[$preferencesPath] = (Get-FileHash -LiteralPath $preferencesPath -Algorithm SHA256).Hash

    $previousRun = (Get-ScheduledTaskInfo -TaskName $ownedTask -TaskPath '\').LastRunTime
    Start-ScheduledTask -TaskName $ownedTask -TaskPath '\'
    $wait = [Diagnostics.Stopwatch]::StartNew()
    $taskRunningResult = 0x00041301 # SCHED_S_TASK_RUNNING
    do {
        Start-Sleep -Milliseconds 250
        $state = (Get-ScheduledTask -TaskName $ownedTask -TaskPath '\').State
        $run = Get-ScheduledTaskInfo -TaskName $ownedTask -TaskPath '\'
        # The task state and last result can update between these reads.
        $finished = $run.LastRunTime -gt $previousRun -and $state -eq 'Ready' -and
            $run.LastTaskResult -ne $taskRunningResult
    } until ($finished -or $wait.Elapsed.TotalSeconds -ge 30)
    if (!$finished -or $run.LastTaskResult -ne 0) {
        throw "Task Scheduler did not complete the repaired task successfully. State $state, result $($run.LastTaskResult)."
    }
    $events = Get-Content -LiteralPath (Join-Path $dataDirectory 'Diagnostics/activity.log')
    if (!($events -cmatch '\tupdates\tscheduled-no-update(?:\tduration-ms=\d+)?$')) {
        throw 'The scheduled update did not log a no-update result for the absent ChatGPT app.'
    }
    if (Test-Path -LiteralPath $saved.Downloads.CacheDirectory) {
        throw 'The scheduled update created a download cache without ChatGPT installed.'
    }
    'Install and updates repaired the daily task. Task Scheduler ran it successfully with ChatGPT absent.'
}
catch {
    Write-Warning "Installation check failed before cleanup at line $($_.InvocationInfo.ScriptLineNumber): $($_.Exception.Message)"
    throw
}
finally {
    try {
        $uninstaller = Get-ChildItem -LiteralPath $program -Filter 'unins*.exe' -File -ErrorAction SilentlyContinue |
            Select-Object -First 1
        if ($uninstaller) {
            $remove = Start-Process -FilePath $uninstaller.FullName -ArgumentList $arguments -Wait -PassThru -WindowStyle Hidden
            if ($remove.ExitCode -ne 0) { throw "Uninstaller exit code $($remove.ExitCode)." }
        }
        if ($createdTasks.Count -eq 2) {
            $remainingTasks = @(Get-ScheduledTask -TaskPath '\').TaskName
            if ($ownedTask -in $remainingTasks) { throw 'Uninstall left the manager update task registered.' }
            if ($foreignTask -notin $remainingTasks) { throw 'Uninstall removed an unrelated scheduled task.' }
        }
    }
    finally {
        foreach ($name in $createdTasks) {
            Unregister-ScheduledTask -TaskName $name -TaskPath '\' -Confirm:$false -ErrorAction SilentlyContinue
        }
    }
}

foreach ($entry in @($exe, $registration, $protocol, $shortcut)) {
    if (Test-Path -LiteralPath $entry) { throw "Uninstall left a registered installation entry: $entry" }
}
Assert-PreservedData 'Uninstall'
"Setup installed and removed the native $Architecture manager, Start shortcut and protocol."
'Uninstall preserved preferences and the theme archive byte for byte.'
'Uninstall removed the manager schedule and preserved the unrelated task.'
