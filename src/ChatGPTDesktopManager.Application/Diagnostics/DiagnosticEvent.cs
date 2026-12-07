namespace ChatGPTDesktopManager.Application.Diagnostics;

public sealed record DiagnosticEvent(
    DateTimeOffset Timestamp, string Feature, string EventName, string? SafeSummary = null, int? NativeError = null);
