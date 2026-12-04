$ErrorActionPreference = 'Stop'
$guard = Join-Path $PSScriptRoot '../../scripts/Verify-PublicRelease.ps1'
$fixture = Join-Path ([IO.Path]::GetTempPath()) "desktop-manager-release-test-$([Guid]::NewGuid())"
New-Item -ItemType Directory -Path $fixture | Out-Null
$caseCount = 0

function Assert-Guard([bool] $expected, [string] $artifact = '') {
    $actual = $true
    try {
        & $guard -RepoRoot $fixture -ArtifactPath $artifact
    } catch {
        $actual = $false
    }
    if ($actual -ne $expected) {
        throw "Expected release guard pass=$expected for fixture case $script:caseCount."
    }
    $script:caseCount++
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

    Add-Type -AssemblyName System.IO.Compression
    $archivePath = Join-Path $fixture 'candidate.zip'
    $archive = [IO.Compression.ZipFile]::Open($archivePath, [IO.Compression.ZipArchiveMode]::Create)
    try { $null = $archive.CreateEntry('project/BaK/example.txt') }
    finally { $archive.Dispose() }
    Assert-Guard $false $archivePath

    Remove-Item -LiteralPath (Join-Path $fixture 'LICENSE')
    Assert-Guard $false
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot '../../LICENSE') -Destination $fixture

    'bak/*' | Set-Content -LiteralPath (Join-Path $fixture '.gitignore')
    Assert-Guard $false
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
