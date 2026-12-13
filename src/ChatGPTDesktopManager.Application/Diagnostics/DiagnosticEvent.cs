namespace ChatGPTDesktopManager.Application.Diagnostics;

public enum DiagnosticUnit { Milliseconds, Bytes, Count }

public readonly record struct DiagnosticMeasurement(DiagnosticUnit Unit, long Value);

public sealed record DiagnosticEvent(
    DateTimeOffset Timestamp, string Feature, string EventName, string? SafeSummary = null, int? NativeError = null,
    DiagnosticMeasurement? Measurement = null, Version? PackageVersion = null, NetworkFailure? NetworkError = null);
