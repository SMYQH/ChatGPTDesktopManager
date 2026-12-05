[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string] $InnoCompiler,
    [string] $OutputDirectory
)

$ErrorActionPreference = 'Stop'
$compiler = (Resolve-Path -LiteralPath $InnoCompiler).Path
$root = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
$projectDirectory = Join-Path $root 'src/ChatGPTDesktopManager.App'
$project = Join-Path $projectDirectory 'ChatGPTDesktopManager.App.csproj'
$version = ([xml](Get-Content -LiteralPath $project -Raw)).SelectSingleNode('/Project/PropertyGroup/Version').InnerText
if ($version -notmatch '^[0-9]+(\.[0-9]+){2,3}$') { throw 'Expected a three- or four-part manager version.' }

if (!$OutputDirectory) { $OutputDirectory = Join-Path $root "artifacts/windows-$version" }
$outputRoot = [IO.Path]::GetFullPath($OutputDirectory)
if (Test-Path -LiteralPath $outputRoot) { throw "Choose a new output directory: $outputRoot" }
$outputParent = [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($outputRoot)).FullName
$staging = [IO.Directory]::CreateDirectory((Join-Path $outputParent ([IO.Path]::GetRandomFileName()))).FullName
$payload = Join-Path $staging 'payload'
$delivery = [IO.Directory]::CreateDirectory((Join-Path $staging 'delivery')).FullName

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

try {
    foreach ($platform in @('x64', 'ARM64')) {
        $architecture = $platform.ToLowerInvariant()
        $published = Join-Path $payload $architecture
        # Each delivery project has one target framework. Shorten paths for the native WinUI tools.
        dotnet publish $project -c Release -p:Platform=$platform --self-contained `
            -p:AppendTargetFrameworkToOutputPath=false -p:CopyOutputSymbolsToPublishDirectory=false -o $published
        if ($LASTEXITCODE -ne 0) { throw "Publishing $platform failed with exit code $LASTEXITCODE." }

        Copy-DotNetNotices $published "win-$architecture"
        foreach ($file in @('ChatGPTDesktopManager.App.exe', 'ChatGPTDesktopManager.App.pri',
            'Microsoft.UI.Xaml.dll', 'coreclr.dll', 'Assets/AppIcon.ico', 'Assets/AppIcon.png',
            'Licenses/ChatGPTDesktopManager-AGPL-3.0.txt')) {
            if (!(Test-Path -LiteralPath (Join-Path $published $file) -PathType Leaf)) {
                throw "The $platform payload is missing $file."
            }
        }
        $unexpected = @(Get-ChildItem -LiteralPath $published -File -Recurse | Where-Object {
            $_.Extension -match '^\.(msix|appx)(bundle)?$' -or $_.Name -eq 'AppxManifest.xml'
        })
        if ($unexpected.Count -ne 0) { throw "Unexpected package data in the $platform payload." }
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
