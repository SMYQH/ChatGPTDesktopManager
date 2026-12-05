[CmdletBinding(DefaultParameterSetName = 'Package')]
param(
    [Parameter(Mandatory, ParameterSetName = 'Package')]
    [string] $InnoCompiler,
    [Parameter(Mandatory, ParameterSetName = 'Publish')]
    [ValidateSet('x64', 'ARM64')]
    [string] $Architecture,
    [Parameter(Mandatory, ParameterSetName = 'Publish')]
    [Parameter(ParameterSetName = 'Package')]
    [string] $OutputDirectory,
    [Parameter(ParameterSetName = 'Package')]
    [string] $PayloadDirectory,
    [switch] $UpgradeCandidate
)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
$projectDirectory = Join-Path $root 'src/ChatGPTDesktopManager.App'
$project = Join-Path $projectDirectory 'ChatGPTDesktopManager.App.csproj'
$version = ([xml](Get-Content -LiteralPath $project -Raw)).SelectSingleNode('/Project/PropertyGroup/Version').InnerText
if ($version -notmatch '^[0-9]+(\.[0-9]+){2,3}$') { throw 'Expected a three- or four-part manager version.' }
$versionArguments = @()
if ($UpgradeCandidate) {
    if ([version]$version -lt [version]'0.0.1') { throw 'Expected v0.0.1 or newer branch source.' }
    if ([version]$version -le [version]'0.0.1.0') {
        $version = '0.0.1.1'
        $versionArguments = @("-p:Version=$version")
    }
}
$fileVersion = [version]$version
if ($fileVersion.Revision -lt 0) { $fileVersion = [version]"$version.0" }

if (!$OutputDirectory) { $OutputDirectory = Join-Path $root "artifacts/windows-$version" }
$outputRoot = [IO.Path]::GetFullPath($OutputDirectory)
if (Test-Path -LiteralPath $outputRoot) { throw "Choose a new output directory: $outputRoot" }

function Copy-DotNetNotices([string] $published, [string] $runtimeId) {
    $runtime = (Get-Content -LiteralPath (Join-Path $published 'ChatGPTDesktopManager.App.runtimeconfig.json') -Raw |
        ConvertFrom-Json).runtimeOptions.includedFrameworks | Where-Object name -eq 'Microsoft.NETCore.App'
    $packageFolders = (Get-Content -LiteralPath (Join-Path $projectDirectory 'obj/project.assets.json') -Raw |
        ConvertFrom-Json).packageFolders.PSObject.Properties.Name
    foreach ($folder in $packageFolders) {
        $package = Join-Path $folder "microsoft.netcore.app.runtime.$runtimeId/$($runtime.version)"
        $license = Join-Path $package 'LICENSE.TXT'
        $notices = Join-Path $package 'THIRD-PARTY-NOTICES.TXT'
        if ((Test-Path -LiteralPath $license) -and (Test-Path -LiteralPath $notices)) {
            $licenses = Join-Path $published 'Licenses/third-party-licenses'
            Copy-Item -LiteralPath $license -Destination (Join-Path $licenses 'DotNet-LICENSE.txt')
            Copy-Item -LiteralPath $notices -Destination (Join-Path $licenses 'DotNet-NOTICES.txt')
            return
        }
    }
    throw "Could not find the .NET license and notices for $runtimeId."
}

function Publish-WindowsPayload([string] $published, [string] $platform) {
    # Each delivery project has one target framework. Shorten paths for the native WinUI tools.
    dotnet publish $project -c Release -p:Platform=$platform @versionArguments --self-contained `
        -p:AppendTargetFrameworkToOutputPath=false -p:CopyOutputSymbolsToPublishDirectory=false -o $published
    if ($LASTEXITCODE -ne 0) { throw "Publishing $platform failed with exit code $LASTEXITCODE." }

    Copy-DotNetNotices $published "win-$($platform.ToLowerInvariant())"
}

function Assert-WindowsPayload([string] $published, [string] $platform) {
    foreach ($file in @('ChatGPTDesktopManager.App.exe', 'ChatGPTDesktopManager.App.dll', 'ChatGPTDesktopManager.App.pri',
        'Microsoft.UI.Xaml.dll', 'coreclr.dll', 'Assets/AppIcon.ico', 'Assets/AppIcon.png',
        'Licenses/ChatGPTDesktopManager-AGPL-3.0.txt', 'Licenses/third-party-licenses/DotNet-LICENSE.txt',
        'Licenses/third-party-licenses/DotNet-NOTICES.txt')) {
        if (!(Test-Path -LiteralPath (Join-Path $published $file) -PathType Leaf)) {
            throw "The $platform payload is missing $file."
        }
    }
    $executable = Join-Path $published 'ChatGPTDesktopManager.App.exe'
    $actualVersion = [Diagnostics.FileVersionInfo]::GetVersionInfo($executable).FileVersion
    if ([version]$actualVersion -ne $fileVersion) {
        throw "The $platform payload version is $actualVersion. Expected $fileVersion."
    }
    if (Test-Path -LiteralPath (Join-Path $published 'test-data')) {
        throw "The $platform payload contains portable test data."
    }
    $unexpected = @(Get-ChildItem -LiteralPath $published -File -Recurse | Where-Object {
        $_.Extension -match '^\.(msix|appx)(bundle)?$' -or $_.Name -eq 'AppxManifest.xml'
    })
    if ($unexpected.Count -ne 0) { throw "Unexpected package data in the $platform payload." }
    "Verified $platform payload version $actualVersion."
}

if ($PSCmdlet.ParameterSetName -eq 'Publish') {
    Publish-WindowsPayload $outputRoot $Architecture
    Assert-WindowsPayload $outputRoot $Architecture
    return
}

$compiler = (Resolve-Path -LiteralPath $InnoCompiler).Path
if ($PayloadDirectory) {
    $payload = (Resolve-Path -LiteralPath $PayloadDirectory).Path
    if ($outputRoot.StartsWith($payload.TrimEnd([IO.Path]::DirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar,
        [StringComparison]::OrdinalIgnoreCase)) {
        throw 'Choose an output directory outside the tested payload directory.'
    }
    if (@(Get-ChildItem -LiteralPath $payload -Force).Count -ne 2) {
        throw 'The tested payload directory must contain only x64 and arm64.'
    }
}

$outputParent = [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($outputRoot)).FullName
$staging = [IO.Directory]::CreateDirectory((Join-Path $outputParent ([IO.Path]::GetRandomFileName()))).FullName
$delivery = [IO.Directory]::CreateDirectory((Join-Path $staging 'delivery')).FullName

try {
    if (!$PayloadDirectory) { $payload = Join-Path $staging 'payload' }
    foreach ($platform in @('x64', 'ARM64')) {
        $published = Join-Path $payload ($platform.ToLowerInvariant())
        if (!$PayloadDirectory) { Publish-WindowsPayload $published $platform }
        Assert-WindowsPayload $published $platform
    }

    $installerScript = Join-Path $PSScriptRoot 'Setup.iss'
    & $compiler --no-signing "--output-dir=$delivery" "--define=ManagerVersion=$version" "--define=PayloadDirectory=$payload" $installerScript
    if ($LASTEXITCODE -ne 0) { throw "Compiling Setup.exe failed with exit code $LASTEXITCODE." }

    $portable = Join-Path $delivery 'protable.zip'
    [IO.Compression.ZipFile]::CreateFromDirectory($payload, $portable, [IO.Compression.CompressionLevel]::Optimal, $false)
    $isSourceExport = !(Test-Path -LiteralPath (Join-Path $root '.git'))
    & (Join-Path $PSScriptRoot 'Verify-PublicRelease.ps1') -RepoRoot $root -ArtifactPath $portable -ArchiveOnly:$isSourceExport

    $checksums = foreach ($file in @('Setup.exe', 'protable.zip')) {
        $hash = (Get-FileHash -LiteralPath (Join-Path $delivery $file) -Algorithm SHA256).Hash.ToLowerInvariant()
        "$hash  $file"
    }
    $checksums | Set-Content -LiteralPath (Join-Path $delivery 'SHA256SUMS.txt') -Encoding ascii
    [IO.Directory]::Move($delivery, $outputRoot)
    Get-ChildItem -LiteralPath $outputRoot -File | Select-Object Name, Length, FullName
}
finally {
    if ($staging.StartsWith($outputParent.TrimEnd([IO.Path]::DirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar,
        [StringComparison]::OrdinalIgnoreCase) -and (Split-Path -Parent $staging) -eq $outputParent) {
        Remove-Item -LiteralPath $staging -Recurse -Force
    }
}
