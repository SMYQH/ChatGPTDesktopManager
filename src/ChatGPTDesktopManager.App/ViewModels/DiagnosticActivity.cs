using System.Globalization;
using ChatGPTDesktopManager.Application.Diagnostics;

namespace ChatGPTDesktopManager.App.ViewModels;

public sealed record DiagnosticActivity(DateTimeOffset Timestamp, string Feature, string Name, string Detail,
    NetworkFailure? NetworkError, bool IsIssue);

internal sealed class DiagnosticPreview
{
    private const int Limit = 12;
    public int EventCount { get; private set; }
    public int IssueCount { get; private set; }
    public List<DiagnosticActivity> Recent { get; } = [];
    public List<DiagnosticActivity> Issues { get; } = [];

    // Only consume the log's sanitized export. Keep a separate window for issues so that
    // frequent progress and startup events cannot push an older failure out of the filter.
    public static DiagnosticPreview FromSanitized(ReadOnlySpan<char> text)
    {
        var preview = new DiagnosticPreview();
        while (!text.IsEmpty)
        {
            var start = text.LastIndexOf('\n') + 1;
            var line = text[start..].TrimEnd('\r');
            text = start == 0 ? [] : text[..(start - 1)];
            if (!line.IsEmpty)
                preview.Add(line);
        }
        return preview;
    }

    private void Add(ReadOnlySpan<char> line)
    {
        Span<Range> fields = stackalloc Range[5];
        var count = line.Split(fields, '\t');
        if (count < 3)
            return;
        var name = line[fields[2]];
        var issue = IsIssue(name);
        EventCount++;
        if (issue)
            IssueCount++;
        if (Recent.Count == Limit && (!issue || Issues.Count == Limit))
            return;

        if (!DateTimeOffset.TryParseExact(line[fields[0]], "O", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var timestamp))
            return;
        var entry = new DiagnosticActivity(timestamp, line[fields[1]].ToString(), name.ToString(),
            count >= 4 ? line[fields[3]].ToString() : "",
            count == 5 ? NetworkFailure.Parse(line[fields[4]]) : null, issue);
        if (Recent.Count < Limit)
            Recent.Add(entry);
        if (issue)
            Issues.Add(entry);
    }

    private static bool IsIssue(ReadOnlySpan<char> name)
    {
        if (name.StartsWith("deploy-verification-", StringComparison.Ordinal))
            return true;

        var outcome = name[(name.LastIndexOf('-') + 1)..];
        return outcome is "failed" or "timeout" or "busy" or "invalid" or "denied" or "conflict"
            or "blocked" or "unverified" or "unavailable" or "unsupported" or "rejected" or "unreadable"
            or "lost" or "covered" or "missing" or "mismatch" or "error" or "pending" or "restricted"
            || name is "check-appx-disabled" or "check-licensing-disabled" or "deploy-deferred"
                or "deploy-no-release" or "connection-socket-closed" or "connection-document-changed"
                or "connection-target-ended" or "connection-stylesheet-removed"
                or "connection-message-too-large" or "apply-wallpaper-not-rendered" or "resume-wallpaper-not-rendered"
                or "start-app-must-exit"
                or "start-dream-skin-active" or "restore-no-backup" or "disable-no-backup" or "schedule-state-inactive"
            || name.Contains("-invalid-", StringComparison.Ordinal)
            || name.EndsWith("-insufficient-space", StringComparison.Ordinal)
            || name.EndsWith("-source-changed", StringComparison.Ordinal)
            || name.EndsWith("-service-disabled", StringComparison.Ordinal)
            || name.EndsWith("-untrusted-certificate", StringComparison.Ordinal);
    }
}
