[CmdletBinding(DefaultParameterSetName = 'PrepareAssets')]
param(
    [Parameter(Mandatory)]
    [string] $Tag,
    [Parameter(Mandatory, ParameterSetName = 'PrepareAssets')]
    [string] $DeliveryDirectory,
    [Parameter(Mandatory, ParameterSetName = 'PrepareAssets')]
    [string] $OutputDirectory,
    [Parameter(Mandatory, ParameterSetName = 'ValidateTag')]
    [switch] $ValidateTagOnly
)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
$project = Join-Path $root 'src/ChatGPTDesktopManager.App/ChatGPTDesktopManager.App.csproj'
$version = ([xml](Get-Content -LiteralPath $project -Raw)).SelectSingleNode('/Project/PropertyGroup/Version').InnerText
if ($Tag -cne "v$version" -or $Tag -cnotmatch '^v(0|[1-9][0-9]*)(\.(0|[1-9][0-9]*)){2}$') {
    throw "The release tag must match the three-part project version v$version."
}
if ($ValidateTagOnly) { return }

$delivery = (Resolve-Path -LiteralPath $DeliveryDirectory).Path
$setup = Join-Path $delivery 'Setup.exe'
$testZip = Join-Path $delivery 'protable.zip'
$installerHash = (Get-FileHash -LiteralPath $setup -Algorithm SHA256).Hash.ToLowerInvariant()
if ("$installerHash  Setup.exe" -cnotin (Get-Content -LiteralPath (Join-Path $delivery 'SHA256SUMS.txt'))) {
    throw 'The installer differs from the verified delivery manifest.'
}
if ((Get-AuthenticodeSignature -LiteralPath $setup).Status -ne 'NotSigned') {
    throw 'The manager installer must be unsigned.'
}
$installerVersion = (Get-Item -LiteralPath $setup).VersionInfo.FileVersionRaw
if ($installerVersion -ne [version]"$version.0") {
    throw "The installer version $installerVersion does not match $version."
}

$output = [IO.Path]::GetFullPath($OutputDirectory)
if (Test-Path -LiteralPath $output) { throw "Choose a new release output directory: $output" }
[IO.Directory]::CreateDirectory($output) | Out-Null
$sourceName = "ChatGPTDesktopManager-$version-source.zip"
$source = Join-Path $output $sourceName
git -C $root archive --format=zip --prefix=ChatGPTDesktopManager/ "--output=$source" HEAD
if ($LASTEXITCODE -ne 0) { throw 'Could not archive the release commit.' }
& (Join-Path $PSScriptRoot 'Verify-PublicRelease.ps1') -RepoRoot $root -ArtifactPath $source, $testZip
Copy-Item -LiteralPath $setup -Destination (Join-Path $output 'Setup.exe')
$sourceHash = (Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash.ToLowerInvariant()
"$installerHash  Setup.exe", "$sourceHash  $sourceName" |
    Set-Content -LiteralPath (Join-Path $output 'SHA256SUMS.txt') -Encoding ascii
Get-ChildItem -LiteralPath $output -File | Select-Object Name, Length
