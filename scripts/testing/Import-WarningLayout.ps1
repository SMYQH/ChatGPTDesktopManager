# UI Automation can load before the desktop WindowsBase assembly that supplies Rect.
Add-Type -AssemblyName WindowsBase
$references = @([Windows.Rect].Assembly.Location, 'System.Collections')
Add-Type -LiteralPath "$PSScriptRoot/WindowProbe/WarningLayout.cs" -ReferencedAssemblies $references
