namespace ChatGPTDesktopManager.Application.Diagnostics;

public interface IDiagnosticLog
{
    Task WriteAsync(DiagnosticEvent entry, CancellationToken cancellationToken);
    Task<string> ExportSanitizedAsync(CancellationToken cancellationToken);
    Task ClearAsync(CancellationToken cancellationToken);
}
