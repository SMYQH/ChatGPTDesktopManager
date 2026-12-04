using ChatGPTDesktopManager.Application.Policy;
using Tomlyn;
using Tomlyn.Model;
using Tomlyn.Syntax;

namespace ChatGPTDesktopManager.Windows.Policy;

public sealed class RequirementsTomlEditor : IRequirementsTomlEditor
{
    private const string Features = "features";
    private const string Updates = "in_app_updates";

    public bool? GetInAppUpdates(string document) => ReadPolicy(Parse(document));

    public string SetInAppUpdates(string document, bool? value)
    {
        var syntax = Parse(document);
        var current = ReadPolicy(syntax);
        if (current == value)
            return document;

        var table = syntax.Tables.OfType<TableSyntax>().SingleOrDefault(t => HasKey(t.Name, Features));
        var inline = syntax.KeyValues.FirstOrDefault(e => HasKey(e.Key, Features))?.Value as InlineTableSyntax;
        var entry = table?.Items.FirstOrDefault(e => HasKey(e.Key, Updates))
            ?? syntax.KeyValues.FirstOrDefault(e => HasKey(e.Key, Features, Updates));
        if (inline is not null)
            entry = inline.Items.Select(i => i.KeyValue).FirstOrDefault(e => HasKey(e?.Key, Updates));

        string edited;
        if (entry is not null)
        {
            if (entry.Value is not BooleanValueSyntax { Token: { } token } || entry.Key is null)
                throw new InvalidDataException("The update policy must be a boolean.");

            var end = token.Span.End.Offset + 1;
            if (value is { } replacement)
                edited = document[..token.Span.Offset] + BooleanText(replacement) + document[end..];
            else if (inline is not null)
                edited = RemoveInlineEntry(document, inline, entry, end);
            else
                edited = document.Remove(entry.Key.Span.Offset, end - entry.Key.Span.Offset);
        }
        else if (value is { } setting && current is null)
        {
            edited = InsertEntry(document, syntax, table, inline, setting);
        }
        else
        {
            throw new InvalidDataException("The update policy could not be isolated.");
        }

        if (GetInAppUpdates(edited) != value)
            throw new InvalidDataException("The update policy could not be verified after editing.");
        return edited;
    }

    private static DocumentSyntax Parse(string document)
    {
        var parsed = Toml.Parse(document);
        if (parsed.HasErrors)
            throw new InvalidDataException("Invalid requirements.toml.");
        return parsed;
    }

    private static bool? ReadPolicy(DocumentSyntax document)
    {
        var model = document.ToModel();
        if (!model.TryGetValue(Features, out var featureValue))
            return null;
        if (featureValue is not TomlTable features)
            throw new InvalidDataException("The features policy must be a table.");
        if (!features.TryGetValue(Updates, out var value))
            return null;
        return value is bool enabled
            ? enabled : throw new InvalidDataException("The update policy must be a boolean.");
    }

    private static string InsertEntry(string document, DocumentSyntax syntax, TableSyntax? table,
        InlineTableSyntax? inline, bool setting)
    {
        var assignment = $"{Updates} = {BooleanText(setting)}";
        if (inline?.CloseBrace is { } brace)
        {
            var offset = brace.Span.Offset;
            if (inline.Items.Any())
            {
                while (offset > 0 && document[offset - 1] is ' ' or '\t')
                    offset--;
            }

            return document.Insert(offset, inline.Items.Any() ? $", {assignment}" : $" {assignment} ");
        }

        var newline = document.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        if (table?.CloseBracket is { } closingBracket)
        {
            var newlineOffset = document.IndexOf('\n', closingBracket.Span.End.Offset);
            return newlineOffset >= 0
                ? document.Insert(newlineOffset + 1, assignment + newline)
                : document + newline + assignment + newline;
        }

        if (syntax.KeyValues.Any(e => NameOf(e.Key?.Key) == Features))
        {
            var openBracket = syntax.Tables.FirstOrDefault()?.OpenBracket?.Span.Offset;
            var offset = openBracket is > 0 ? document.LastIndexOf('\n', openBracket.Value - 1) + 1 : document.Length;
            var prefix = offset > 0 && document[offset - 1] != '\n' ? newline : "";
            return document.Insert(offset, $"{prefix}{Features}.{assignment}{newline}");
        }

        var separator = document.Length > 0 && document[^1] != '\n' ? newline : "";
        return $"{document}{separator}[{Features}]{newline}{assignment}{newline}";
    }

    private static string RemoveInlineEntry(string document, InlineTableSyntax inline, KeyValueSyntax entry, int end)
    {
        var items = inline.Items.ToArray();
        var index = Array.FindIndex(items, item => ReferenceEquals(item.KeyValue, entry));
        var start = entry.Key!.Span.Offset;
        if (index == -1)
            throw new InvalidDataException("The inline update policy could not be isolated.");

        if (index < items.Length - 1)
            end = items[index + 1].KeyValue!.Key!.Span.Offset;
        else if (index > 0)
            start = items[index - 1].Comma!.Span.Offset;
        return document.Remove(start, end - start);
    }

    private static bool HasKey(KeySyntax? key, string part, string? child = null) =>
        key is not null && NameOf(key.Key) == part
        && (child is null ? !key.DotKeys.Any()
            : key.DotKeys.Count() == 1 && NameOf(key.DotKeys.First().Key) == child);

    private static string? NameOf(BareKeyOrStringValueSyntax? syntax) => syntax switch
    {
        BareKeySyntax bare => bare.Key?.Text,
        StringValueSyntax quoted => quoted.Value,
        _ => null
    };

    private static string BooleanText(bool value) => value ? "true" : "false";
}
