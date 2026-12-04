[CmdletBinding()]
param(
    [string] $RepoRoot = (Join-Path $PSScriptRoot '..'),
    [string[]] $ArtifactPath = @()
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

$tracked = @(git -C $root ls-files -- ':(icase)bak')
if ($LASTEXITCODE -ne 0) { throw 'Could not check the Git index.' }
if ($tracked.Count -ne 0) { throw 'The Git index includes a tracked bak path.' }

git -C $root check-ignore --quiet -- 'bak/.release-guard'
if ($LASTEXITCODE -ne 0) { throw 'The bak ignore rule is ineffective.' }

Add-Type -AssemblyName System.IO.Compression
foreach ($path in $ArtifactPath) {
    if ([string]::IsNullOrWhiteSpace($path)) { continue }
    $file = (Resolve-Path -LiteralPath $path).Path
    $zip = [IO.Compression.ZipFile]::OpenRead($file)
    try {
        $names = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
        foreach ($entry in $zip.Entries) {
            $name = $entry.FullName.Replace('\', '/').TrimEnd('/')
            if ($name -match '(^/|:|(^|/)(\.{1,2}|bak)(/|$))' -or !$names.Add($name)) {
                throw "Archive contains a prohibited or ambiguous path in $file."
            }
        }
    } finally {
        $zip.Dispose()
    }
}
