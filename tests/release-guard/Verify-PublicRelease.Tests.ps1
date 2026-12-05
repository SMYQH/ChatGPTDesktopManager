$ErrorActionPreference = 'Stop'
$guard = Join-Path $PSScriptRoot '../../scripts/Verify-PublicRelease.ps1'
$fixture = Join-Path ([IO.Path]::GetTempPath()) "desktop-manager-release-test-$([Guid]::NewGuid())"
New-Item -ItemType Directory -Path $fixture | Out-Null
$caseCount = 0

function Assert-Guard([bool] $expected, [string] $artifact = '', [string] $message = '',
    [string] $repoRoot = $fixture, [bool] $archiveOnly = $false) {
    $actual = $true
    $parameters = @{ RepoRoot = $repoRoot; ArtifactPath = $artifact }
    if ($archiveOnly) { $parameters.ArchiveOnly = $true }
    try {
        & $guard @parameters
    } catch {
        $actual = $false
        if ($message -and $_.Exception.Message -notlike "*$message*") {
            throw
        }
    }
    if ($actual -ne $expected) {
        throw "Expected release guard pass=$expected for fixture case $script:caseCount."
    }
    $script:caseCount++
}

function Commit-Fixture([string] $message) {
    $hooks = Join-Path $fixture 'no-hooks'
    git -C $fixture -c user.name='Release Guard Fixture' -c user.email='release-guard@example.invalid' `
        -c commit.gpgSign=false -c "core.hooksPath=$hooks" commit --quiet -m $message
    if ($LASTEXITCODE -ne 0) { throw "Could not commit the fixture: $message" }
}

function New-NestedArchive([string] $path, [string] $packageName, [string] $entryName) {
    $inner = Join-Path $fixture ([Guid]::NewGuid().ToString() + '.zip')
    $package = [IO.Compression.ZipFile]::Open($inner, [IO.Compression.ZipArchiveMode]::Create)
    try { $null = $package.CreateEntry($entryName) }
    finally { $package.Dispose() }

    $archive = [IO.Compression.ZipFile]::Open($path, [IO.Compression.ZipArchiveMode]::Create)
    try { $null = [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $inner, $packageName) }
    finally { $archive.Dispose() }
}

try {
    git -C $fixture init --quiet
    if ($LASTEXITCODE -ne 0) { throw 'Could not initialize the fixture repository.' }
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot '../../LICENSE') -Destination $fixture
    '/bak/' | Set-Content -LiteralPath (Join-Path $fixture '.gitignore')
    Assert-Guard $true

    New-Item -ItemType Directory -Path (Join-Path $fixture 'bak') | Out-Null
    'Synthetic test file' | Set-Content -LiteralPath (Join-Path $fixture 'bak/example.txt')
    git -C $fixture -c core.autocrlf=false add -f -- bak/example.txt
    if ($LASTEXITCODE -ne 0) { throw 'Could not stage the fixture archive file.' }
    Assert-Guard $false
    git -C $fixture rm --cached --quiet -- bak/example.txt
    if ($LASTEXITCODE -ne 0) { throw 'Could not clear the fixture index.' }

    $nested = Join-Path $fixture 'project/BaK'
    New-Item -ItemType Directory -Path $nested | Out-Null
    'Synthetic test file' | Set-Content -LiteralPath (Join-Path $nested 'example.txt')
    git -C $fixture -c core.autocrlf=false add -- project/BaK/example.txt
    if ($LASTEXITCODE -ne 0) { throw 'Could not stage the nested Git fixture.' }
    Assert-Guard $false '' 'The Git index includes a tracked bak path.'
    git -C $fixture rm --cached --quiet -- project/BaK/example.txt
    if ($LASTEXITCODE -ne 0) { throw 'Could not clear the nested Git fixture.' }

    Add-Type -AssemblyName System.IO.Compression
    $archivePath = Join-Path $fixture 'candidate.zip'
    $archive = [IO.Compression.ZipFile]::Open($archivePath, [IO.Compression.ZipArchiveMode]::Create)
    try { $null = $archive.CreateEntry('project/BaK/example.txt') }
    finally { $archive.Dispose() }
    Assert-Guard $false $archivePath

    $candidate = Join-Path $fixture 'valid-candidate.zip'
    New-NestedArchive $candidate 'project-source.zip' 'project/src/example.cs'
    Assert-Guard $true $candidate

    $candidate = Join-Path $fixture 'legacy-source-candidate.zip'
    New-NestedArchive $candidate 'project-source.zip' 'project/BaK/example.txt'
    Assert-Guard $false $candidate 'project-source.zip'

    $export = Join-Path $fixture 'source-export'
    New-Item -ItemType Directory -Path $export | Out-Null
    Copy-Item -LiteralPath (Join-Path $fixture 'LICENSE'), (Join-Path $fixture '.gitignore') -Destination $export
    Assert-Guard $true (Join-Path $fixture 'valid-candidate.zip') '' $export $true
    Assert-Guard $false $candidate 'project-source.zip' $export $true
    Assert-Guard $false '' 'Archive-only verification requires an artifact.' $export $true
    Assert-Guard $false '' 'Release verification requires the root of a Git checkout.' $export

    $candidate = Join-Path $fixture 'legacy-package-candidate.zip'
    New-NestedArchive $candidate 'project-x64.msix' 'Assets/bak/example.txt'
    Assert-Guard $false $candidate 'project-x64.msix'

    $candidate = Join-Path $fixture 'invalid-package-candidate.zip'
    $archive = [IO.Compression.ZipFile]::Open($candidate, [IO.Compression.ZipArchiveMode]::Create)
    try { $null = $archive.CreateEntry('invalid.msix') }
    finally { $archive.Dispose() }
    Assert-Guard $false $candidate 'invalid.msix'

    Remove-Item -LiteralPath (Join-Path $fixture 'LICENSE')
    Assert-Guard $false
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot '../../LICENSE') -Destination $fixture

    'bak/*' | Set-Content -LiteralPath (Join-Path $fixture '.gitignore')
    Assert-Guard $false

    '/bak/' | Set-Content -LiteralPath (Join-Path $fixture '.gitignore')
    git -C $fixture -c core.autocrlf=false add -- .gitignore LICENSE
    if ($LASTEXITCODE -ne 0) { throw 'Could not stage the fixture baseline.' }
    Commit-Fixture 'Clean baseline'
    Assert-Guard $true

    git -C $fixture -c core.autocrlf=false add -- project/BaK/example.txt
    if ($LASTEXITCODE -ne 0) { throw 'Could not stage the historical fixture file.' }
    Commit-Fixture 'Add a synthetic legacy file'
    git -C $fixture rm --cached --quiet -- project/BaK/example.txt
    if ($LASTEXITCODE -ne 0) { throw 'Could not remove the historical fixture file from the index.' }
    Commit-Fixture 'Remove the synthetic legacy file'
    Assert-Guard $false '' 'The Git history includes a tracked bak path.'

    $shallow = Join-Path $fixture 'shallow'
    git clone --depth 1 --no-local --quiet -- $fixture $shallow
    if ($LASTEXITCODE -ne 0) { throw 'Could not clone the shallow fixture.' }
    Assert-Guard $false '' 'The Git repository is shallow.' $shallow

    Write-Output "Release guard passed $caseCount cases."
} finally {
    # Delete only the synthetic fixture created directly under the system temporary directory.
    $resolved = [IO.Path]::GetFullPath($fixture)
    $tempRoot = [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetFullPath([IO.Path]::GetTempPath()))
    if ([IO.Path]::GetDirectoryName($resolved) -eq $tempRoot -and
        (Split-Path -Leaf $resolved) -like 'desktop-manager-release-test-*') {
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}
