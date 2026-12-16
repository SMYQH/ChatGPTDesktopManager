# Private helpers for Test.ps1. Never dot-source either interactive acceptance script.
function Get-TestRevision([string] $Root) {
    $app = Join-Path $Root 'src/ChatGPTDesktopManager.App/ChatGPTDesktopManager.App.csproj'
    $version = ([xml][IO.File]::ReadAllText($app)).SelectSingleNode('//Version').InnerText
    $commit = 'archive'
    $modified = $true
    $inputs = @('src', 'global.json', 'Directory.Build.props', 'Directory.Build.targets', 'Directory.Packages.props', 'NuGet.config')
    if ((Test-Path -LiteralPath (Join-Path $Root '.git')) -and (Get-Command git -ErrorAction SilentlyContinue)) {
        $sha = git -C $Root rev-parse --verify HEAD
        if ($LASTEXITCODE -eq 0 -and $sha -match '^[0-9a-f]{40,64}$') {
            $commit = $sha
            $diff = git -C $Root --no-optional-locks status --porcelain --untracked-files=all -- @inputs
            $modified = ($LASTEXITCODE -ne 0 -or !!$diff)
        }
    }
    $source = Get-InputFingerprint $Root $inputs
    $harness = Get-InputFingerprint $Root @('tests', 'scripts/Test.ps1', 'scripts/testing')
    [ordered]@{ Version = $version; Commit = $commit; Modified = $modified; Source = $source; Harness = $harness }
}

function Test-CurrentRevision($Context) {
    $current = Get-TestRevision $Context.Root
    $expected = $Context.Revision
    return $current.Source -ceq $expected.Source -and $current.Commit -ceq $expected.Commit -and
        $current.Modified -eq $expected.Modified -and $current.Harness -ceq $expected.Harness
}

function Get-InputFingerprint([string] $Root, [string[]] $Paths) {
    $files = foreach ($inputPath in $Paths) {
        $path = Join-Path $Root $inputPath
        if (Test-Path -LiteralPath $path) {
            Get-ChildItem -LiteralPath $path -File -Recurse -Force | Where-Object {
                $relative = [IO.Path]::GetRelativePath($Root, $_.FullName)
                $relative -notmatch '(^|[\\/])(bin|obj|AppPackages|test-data|\.vs)[\\/]' -and $_.Extension -ne '.user'
            }
        }
    }
    $manifest = foreach ($item in $files | Sort-Object FullName) {
        [IO.Path]::GetRelativePath($Root, $item.FullName).Replace('\', '/') + ' ' +
            (Get-FileHash -LiteralPath $item.FullName -Algorithm SHA256).Hash
    }
    [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes(($manifest -join "`n"))))
}

function New-TestFinding([string] $Name, [ValidateSet('Passed','Failed','Skipped','NotRun')] [string] $Outcome,
    [string] $Reason = '', [double] $DurationMs = 0, $Data = $null) {
    [pscustomobject]@{ Name = $Name; Outcome = $Outcome; Reason = $Reason
        DurationMs = [Math]::Round($DurationMs, 2); Data = $Data }
}

function Get-TestSummary([object[]] $Items) {
    $counts = [ordered]@{ Total = $Items.Count; Passed = 0; Failed = 0; Skipped = 0; NotRun = 0 }
    foreach ($item in $Items) {
        if ($item.Outcome -notin @('Passed','Failed','Skipped','NotRun')) { throw 'Unknown test outcome.' }
        $counts[$item.Outcome]++
    }
    $counts
}

function Get-TestExitCode($Counts) {
    if ($Counts.Failed) { return 1 }
    if (!$Counts.Total -or !$Counts.Passed -or $Counts.Skipped -or $Counts.NotRun) { return 2 }
    return 0
}

function Get-TestPhases([string] $Mode) {
    if ($Mode -in 'Headless','All') { 'Headless' }
    if ($Mode -in 'Headed','All') { 'Headed' }
}

function Invoke-TestTool($Context, [string[]] $Arguments, [string] $Request = '', [int] $TimeoutSeconds = 600) {
    # Use the installed SDK in a console-free child. Never inherit the opt-in WPF screenshot setting.
    $info = [Diagnostics.ProcessStartInfo]::new()
    $info.FileName = (Get-Command dotnet -CommandType Application | Select-Object -First 1).Source
    $info.WorkingDirectory = $Context.Root
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    $info.RedirectStandardOutput = $info.RedirectStandardError = $info.RedirectStandardInput = $true
    $info.StandardInputEncoding = [Text.UTF8Encoding]::new($false)
    $info.StandardOutputEncoding = [Text.UTF8Encoding]::new($false)
    foreach ($argument in $Arguments) { $info.ArgumentList.Add($argument) }
    foreach ($key in 'DESKTOP_MANAGER_WALLPAPER_SCREENSHOTS','DESKTOP_MANAGER_WALLPAPER_HEADLESS_CHROMIUM',
        'DESKTOP_MANAGER_TEST_METRICS','DESKTOP_MANAGER_PRIVATE_VISUAL','DESKTOP_MANAGER_ISOLATED_NETWORK',
        'DESKTOP_MANAGER_INSTALLED_STYLES') {
        $null = $info.Environment.Remove($key)
    }
    $info.Environment['DOTNET_CLI_UI_LANGUAGE'] = 'en'
    $info.Environment['DOTNET_CLI_TELEMETRY_OPTOUT'] = '1'
    $info.Environment['DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE'] = 'true'
    $info.Environment['NUGET_EXE_NO_PROMPT'] = '1'
    if ($Arguments[0] -eq 'test') {
        if ($Context.Browser) { $info.Environment['DESKTOP_MANAGER_WALLPAPER_HEADLESS_CHROMIUM'] = $Context.Browser }
        $info.Environment['DESKTOP_MANAGER_TEST_METRICS'] = $Context.Output
        if ($Context.TempData) { $info.Environment['TMP'] = $info.Environment['TEMP'] = $Context.TempData }
    }
    $child = [Diagnostics.Process]::new()
    $child.StartInfo = $info
    try {
        if (!$child.Start()) { throw 'Could not start test tool.' }
        $output = $child.StandardOutput.ReadToEndAsync()
        $errors = $child.StandardError.ReadToEndAsync()
        if ($Request) { $child.StandardInput.Write($Request) }
        $child.StandardInput.Close()
        if (!$child.WaitForExit($TimeoutSeconds * 1000)) {
            # Only this helper belongs to the runner. Supplied PIDs are never cleanup targets.
            if (!$child.HasExited) { $child.Kill() }
            throw [TimeoutException]::new('Test helper timed out.')
        }
        [pscustomobject]@{ Code = $child.ExitCode; Text = $output.GetAwaiter().GetResult(); Error = $errors.GetAwaiter().GetResult() }
    }
    finally { $child.Dispose() }
}

function Get-ControlInventory([string] $Root) {
    $views = Join-Path $Root 'src/ChatGPTDesktopManager.App/Views'
    $namespace = 'http://schemas.microsoft.com/winfx/2006/xaml'
    foreach ($file in Get-ChildItem -LiteralPath $views -Filter '*.xaml' -File | Sort-Object Name) {
        $xml = [xml][IO.File]::ReadAllText($file.FullName)
        foreach ($node in $xml.SelectNodes('//*')) {
            if ($node.LocalName -notin 'Button','HyperlinkButton','TextBox','CheckBox','ComboBox','ListView',
                'Slider','ToggleSwitch','RadioButton','InfoBar','ScrollViewer','ProgressBar','ProgressRing','Image') { continue }
            $id = $node.GetAttribute('AutomationProperties.AutomationId')
            if (!$id) { $id = $node.GetAttribute('Name', $namespace) }
            $purpose = $node.GetAttribute('Uid', $namespace)
            if (!$purpose) { $purpose = $node.GetAttribute('Click') }
            if (!$purpose) { $purpose = $node.GetAttribute('Command') }
            if (!$purpose) { $purpose = $id }
            if (!$id) { $id = $purpose }
            [pscustomobject]@{
                Page = $file.BaseName; Id = $id; Kind = $node.LocalName; Purpose = $purpose
                States = if ($node.LocalName -in 'Button','HyperlinkButton','RadioButton','ToggleSwitch','CheckBox','ComboBox','ListView','Slider','TextBox') {
                    'idle,hover,pressed,selected,focus,disabled,busy'
                } else { 'visible,hidden,updated' }
                Result = 'NotRun'; Observed = $null; Fixture = @()
            }
        }
    }
    foreach ($section in 'Install','Appearance','Settings','Diagnostics') {
        [pscustomobject]@{ Page = 'ShellPage'; Id = 'Navigation' + $section; Kind = 'NavigationViewItem'
            Purpose = $section; States = 'idle,hover,pressed,selected,focus,disabled'; Result = 'NotRun'; Observed = $null; Fixture = @() }
    }
}

function Write-NewTestFile([string] $Path, [string] $Value) {
    $stream = [IO.File]::Open($Path, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
    try { $stream.Write([Text.Encoding]::UTF8.GetBytes($Value)) }
    finally { $stream.Dispose() }
}
