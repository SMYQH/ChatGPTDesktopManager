using System.Text.RegularExpressions;

namespace ChatGPTDesktopManager.Core.Appearance;

public static partial class SafeThemeCss
{
    public static void Validate(string css)
    {
        if (css.Length > 8192 || css.Any(character => character > 127 ||
                (char.IsControl(character) && character is not ('\r' or '\n' or '\t'))))
            throw InvalidCss();

        var index = 0;
        foreach (Match rule in RulePattern().Matches(css))
        {
            if (!css.AsSpan(index, rule.Index - index).Trim().IsEmpty)
                throw InvalidCss();
            var selector = rule.Groups[1].Value.Trim();
            if (selector is not ("body" or "body ::selection"))
                throw InvalidCss();

            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var input in rule.Groups[2].Value.Split(';'))
            {
                var declaration = input.Trim();
                if (declaration.Length == 0)
                    continue;
                var separator = declaration.IndexOf(':');
                if (separator <= 0)
                    throw InvalidCss();
                var property = declaration[..separator].Trim();
                var value = declaration[(separator + 1)..].Trim();
                if (!seen.Add(property) || !IsAllowed(selector, property, value))
                    throw InvalidCss();
            }
            index = rule.Index + rule.Length;
        }
        if (!css.AsSpan(index).Trim().IsEmpty)
            throw InvalidCss();
    }

    private static bool IsAllowed(string selector, string property, string value) =>
        property switch
        {
            "color" or "background-color" => HexColor().IsMatch(value),
            "font-family" when selector == "body" => value is "system-ui" or "sans-serif" or "serif" or "monospace",
            _ => false
        };

    private static InvalidDataException InvalidCss() => new("The theme contains unsupported CSS.");

    [GeneratedRegex(@"([^{}]+)\{([^{}]*)\}", RegexOptions.NonBacktracking | RegexOptions.CultureInvariant)]
    private static partial Regex RulePattern();

    [GeneratedRegex(@"\A#(?:[A-Fa-f0-9]{3}|[A-Fa-f0-9]{6})\z",
        RegexOptions.NonBacktracking | RegexOptions.CultureInvariant)]
    private static partial Regex HexColor();
}
