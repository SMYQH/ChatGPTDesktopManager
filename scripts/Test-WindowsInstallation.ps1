[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string] $Installer
)

$ErrorActionPreference = 'Stop'
$setup = Get-Item -LiteralPath $Installer
$program = Join-Path ([Environment]::GetFolderPath('ProgramFiles')) 'ChatGPT Desktop Manager'
$exe = Join-Path $program 'ChatGPTDesktopManager.App.exe'
$registration = 'HKLM:\Software\ChatGPTDesktopManager'
$protocol = 'HKLM:\Software\Classes\dreamskin\shell\open\command'
$shortcut = Join-Path ([Environment]::GetFolderPath('CommonPrograms')) 'ChatGPT Desktop Manager/ChatGPT Desktop Manager.lnk'
if ((Test-Path -LiteralPath $program) -or (Test-Path -LiteralPath $registration) -or (Test-Path -LiteralPath $protocol)) {
    throw 'This installer test requires a clean Windows test machine.'
}

$arguments = @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART')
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
    if (!(Test-Path -LiteralPath $shortcut -PathType Leaf)) { throw 'Setup did not create the Start shortcut.' }
    if ((Get-Item -LiteralPath $protocol).GetValue('') -ne ('"' + $exe + '" "----ms-protocol:%1"')) {
        throw 'Setup did not register the expected protocol command.'
    }
    $probe = Start-Process -FilePath $exe -ArgumentList '--scheduled-chatgpt-update' -Wait -PassThru -WindowStyle Hidden
    if ($probe.ExitCode -ne 0) { throw "The installed app could not start in its default update mode ($($probe.ExitCode))." }
}
finally {
    $uninstaller = Get-ChildItem -LiteralPath $program -Filter 'unins*.exe' -File -ErrorAction SilentlyContinue |
        Select-Object -First 1
    if ($uninstaller) {
        $remove = Start-Process -FilePath $uninstaller.FullName -ArgumentList $arguments -Wait -PassThru -WindowStyle Hidden
        if ($remove.ExitCode -ne 0) { throw "Uninstaller exit code $($remove.ExitCode)." }
    }
}

foreach ($entry in @($exe, $registration, $protocol, $shortcut)) {
    if (Test-Path -LiteralPath $entry) { throw "Uninstall left a registered installation entry: $entry" }
}
'Setup installed and removed the manager, Start shortcut and protocol on Windows.'
