[CmdletBinding()]
param(
    [string] $RepoRoot = (Join-Path $PSScriptRoot '..'),
    [string[]] $ArtifactPath = @(),
    [switch] $ArchiveOnly
)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath $RepoRoot).Path
$license = Join-Path $root 'LICENSE'
if (!(Test-Path -LiteralPath $license -PathType Leaf) -or
    (Get-Item -LiteralPath $license).Length -lt 30000 -or
    (Get-Content -LiteralPath $license -Raw) -notmatch '(?s)GNU AFFERO GENERAL PUBLIC LICENSE.+Version 3, 19 November 2007.+END OF TERMS AND CONDITIONS') {
    throw 'The repository requires the full AGPL-3.0 LICENSE.'
}
if ('/bak/' -cnotin (Get-Content -LiteralPath (Join-Path $root '.gitignore'))) {
    throw 'The repository root must ignore /bak/.'
}

$artifacts = @($ArtifactPath | Where-Object { ![string]::IsNullOrWhiteSpace($_) })
if ($ArchiveOnly -and $artifacts.Count -eq 0) { throw 'Archive-only verification requires an artifact.' }

if (!$ArchiveOnly) {
    if (!(Test-Path -LiteralPath (Join-Path $root '.git'))) {
        throw 'Release verification requires the root of a Git checkout.'
    }
    $legacyPaths = @(':(icase,glob)**/bak', ':(icase,glob)**/bak/**')
    $tracked = @(git -C $root ls-files -- @legacyPaths)
    if ($LASTEXITCODE -ne 0) { throw 'Could not check the Git index.' }
    if ($tracked.Count -ne 0) { throw 'The Git index includes a tracked bak path.' }

    git -C $root check-ignore --quiet -- 'bak/.release-guard'
    if ($LASTEXITCODE -ne 0) { throw 'The bak ignore rule is ineffective.' }

    $shallow = git -C $root rev-parse --is-shallow-repository
    if ($LASTEXITCODE -ne 0) { throw 'Could not determine the Git history depth.' }
    if ($shallow -eq 'true') { throw 'The Git repository is shallow. Verify the release in a full checkout.' }

    $head = git -C $root rev-parse --quiet --verify HEAD
    if ($LASTEXITCODE -eq 0) {
        $history = git --no-replace-objects -C $root log --full-history --max-count=1 --format=%H $head -- @legacyPaths
        if ($LASTEXITCODE -ne 0) { throw 'Could not check the Git history.' }
        if ($history) { throw 'The Git history includes a tracked bak path.' }
    } elseif ($LASTEXITCODE -ne 1) {
        throw 'Could not resolve the Git checkout.'
    }
}

Add-Type -AssemblyName System.IO.Compression

function Assert-Archive([IO.Compression.ZipArchive] $archive, [string] $label, [int] $depth, [ref] $remainingBytes) {
    $names = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($entry in $archive.Entries) {
        $path = $entry.FullName.Replace('\', '/')
        $name = $path.TrimEnd('/')
        if ($name -match '(^/|:|(^|/)(\.{1,2}|bak)(/|$))' -or !$names.Add($name)) {
            throw "Archive contains a prohibited or ambiguous path in $label."
        }
        if ($path.EndsWith('/') -or $name -notmatch '\.(zip|msix(bundle)?|appx(bundle)?)$') {
            continue
        }

        $nestedLabel = "$label!$name"
        if ($depth -ge 4 -or $entry.Length -gt $remainingBytes.Value) {
            throw "Nested archive exceeds the verification limit in $nestedLabel."
        }

        # A seekable scratch stream avoids buffering a whole MSIX in memory.
        $scratchPath = Join-Path ([IO.Path]::GetTempPath()) ([IO.Path]::GetRandomFileName())
        $scratch = [IO.FileStream]::new($scratchPath, [IO.FileMode]::CreateNew, [IO.FileAccess]::ReadWrite,
            [IO.FileShare]::None, 65536, [IO.FileOptions]::DeleteOnClose)
        try {
            $source = $entry.Open()
            try {
                $buffer = [byte[]]::new(65536)
                while (($count = $source.Read($buffer, 0, $buffer.Length)) -ne 0) {
                    $remainingBytes.Value -= $count
                    if ($remainingBytes.Value -lt 0 -or $scratch.Length + $count -gt $entry.Length) {
                        throw "Nested archive exceeds its size limit in $nestedLabel."
                    }
                    $scratch.Write($buffer, 0, $count)
                }
            } finally {
                $source.Dispose()
            }
            if ($scratch.Length -ne $entry.Length) {
                throw "Nested archive length does not match the ZIP entry in $nestedLabel."
            }

            $scratch.Position = 0
            $nested = [IO.Compression.ZipArchive]::new($scratch, [IO.Compression.ZipArchiveMode]::Read, $true)
            try {
                Assert-Archive $nested $nestedLabel ($depth + 1) $remainingBytes
            } finally {
                $nested.Dispose()
            }
        } catch {
            throw [IO.InvalidDataException]::new("Could not verify nested archive $nestedLabel. $($_.Exception.Message)",
                $_.Exception)
        } finally {
            $scratch.Dispose()
        }
    }
}

foreach ($path in $artifacts) {
    $file = (Resolve-Path -LiteralPath $path).Path
    $zip = [IO.Compression.ZipFile]::OpenRead($file)
    try {
        $remainingBytes = 1GB
        Assert-Archive $zip $file 0 ([ref] $remainingBytes)
    } finally {
        $zip.Dispose()
    }
}
