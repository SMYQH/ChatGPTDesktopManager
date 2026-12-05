[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string] $Installer,
    [Parameter(Mandatory)]
    [ValidateSet('x64', 'ARM64')]
    [string] $Architecture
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
$program = Join-Path ([Environment]::GetFolderPath('ProgramFiles')) 'ChatGPT Desktop Manager'
$exe = Join-Path $program 'ChatGPTDesktopManager.App.exe'
$registration = 'HKLM:\Software\ChatGPTDesktopManager'
$protocol = 'HKLM:\Software\Classes\dreamskin\shell\open\command'
$shortcut = Join-Path ([Environment]::GetFolderPath('CommonPrograms')) 'ChatGPT Desktop Manager/ChatGPT Desktop Manager.lnk'
if ((Test-Path -LiteralPath $program) -or (Test-Path -LiteralPath $registration) -or (Test-Path -LiteralPath $protocol)) {
    throw 'This installer test requires a clean Windows test machine.'
}

$arguments = @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART')
$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
try { $sid = $identity.User.Value }
finally { $identity.Dispose() }
$ownedTask = "ChatGPTDesktopManager-$sid"
$foreignTask = "$ownedTask-ci-fixture"
$existingTasks = @(Get-ScheduledTask | Where-Object TaskPath -eq '\').TaskName
if ($ownedTask -in $existingTasks -or $foreignTask -in $existingTasks) {
    throw 'This installer test requires unused fixture task names.'
}
$createdTasks = [Collections.Generic.List[string]]::new()

try {
    $install = Start-Process -FilePath $setup.FullName -ArgumentList $arguments -Wait -PassThru -WindowStyle Hidden
    if ($install.ExitCode -ne 0) { throw "Setup exit code $($install.ExitCode)." }
    if ((Get-ItemPropertyValue -LiteralPath $registration -Name InstallPath) -ne $program) {
        throw 'Setup registered an incorrect install path.'
    }
    $app = Get-Item -LiteralPath $exe
    if ($app.VersionInfo.FileVersionRaw -ne $setup.VersionInfo.FileVersionRaw) {
        throw 'Setup and its installed executable have different versions.'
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
    $probe = Start-Process -FilePath $exe -ArgumentList '--scheduled-chatgpt-update' -Wait -PassThru -WindowStyle Hidden
    if ($probe.ExitCode -ne 0) { throw "The installed app could not start in its default update mode ($($probe.ExitCode))." }

    $principal = New-ScheduledTaskPrincipal -UserId $sid -LogonType Interactive -RunLevel Limited
    $settings = New-ScheduledTaskSettingsSet -Disable
    foreach ($name in $ownedTask, $foreignTask) {
        $argument = if ($name -ceq $ownedTask) { '--scheduled-chatgpt-update' } else { '--ci-fixture' }
        $action = New-ScheduledTaskAction -Execute $exe -Argument $argument
        Register-ScheduledTask -TaskName $name -TaskPath '\' -Action $action -Principal $principal -Settings $settings | Out-Null
        $createdTasks.Add($name)
    }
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
"Setup installed and removed the native $Architecture manager, Start shortcut and protocol."
'Uninstall removed the manager schedule and preserved the unrelated task.'
