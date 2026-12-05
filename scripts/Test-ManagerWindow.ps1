[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string] $Executable
)

$ErrorActionPreference = 'Stop'
$app = Get-Item -LiteralPath $Executable
$process = Start-Process -FilePath $app.FullName -WorkingDirectory $app.DirectoryName -PassThru -WindowStyle Hidden
try {
    $wait = [Diagnostics.Stopwatch]::StartNew()
    do {
        $process.Refresh()
        if ($process.HasExited) { throw "Manager exited before opening its window ($($process.ExitCode))." }
        if ($process.MainWindowHandle -ne [IntPtr]::Zero) { break }
        Start-Sleep -Milliseconds 200
    } while ($wait.Elapsed.TotalSeconds -lt 30)

    if ($process.MainWindowHandle -eq [IntPtr]::Zero) { throw 'Manager window did not open within 30 seconds.' }
    if (!$process.CloseMainWindow() -or !$process.WaitForExit(15000)) { throw 'Manager window did not close.' }
    if ($process.ExitCode -ne 0) { throw "Manager exited with code $($process.ExitCode)." }

    'Manager opened and closed its WinUI window.'
}
finally {
    if (!$process.HasExited) {
        $process.Kill()
        $null = $process.WaitForExit(5000)
    }
    $process.Dispose()
}
