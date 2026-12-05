using System.Text.RegularExpressions;

namespace ChatGPTDesktopManager.Core.Appearance;

public static partial class SafeThemeCss
{
    public static void Validate(string css)
    {
        if (css.Length == 0)
            return;
        if (css.Length > 8192)
            throw InvalidCss();
        foreach (var character in css)
        {
            if (character > 127 || (char.IsControl(character) && character is not ('\r' or '\n' or '\t')))
                throw InvalidCss();
        }

        var index = 0;
        foreach (Match rule in RulePattern().Matches(css))
        {
            if (!css.AsSpan(index, rule.Index - index).Trim().IsEmpty)
                throw InvalidCss();
            var selector = rule.Groups[1].ValueSpan.Trim();
            if (selector is not ("body" or "body ::selection"))
                throw InvalidCss();

            var seen = CssProperty.None;
            var declarations = rule.Groups[2].ValueSpan;
            foreach (var range in declarations.Split(';'))
            {
                var declaration = declarations[range].Trim();
                if (declaration.IsEmpty)
                    continue;
                var separator = declaration.IndexOf(':');
                if (separator <= 0)
                    throw InvalidCss();
                var property = declaration[..separator].Trim() switch
                {
                    "color" => CssProperty.Color,
                    "background-color" => CssProperty.BackgroundColor,
                    "font-family" => CssProperty.FontFamily,
                    _ => CssProperty.None
                };
                var value = declaration[(separator + 1)..].Trim();
                if ((seen & property) != CssProperty.None || !IsAllowed(selector, property, value))
                    throw InvalidCss();
                seen |= property;
            }
            index = rule.Index + rule.Length;
        }
        if (!css.AsSpan(index).Trim().IsEmpty)
            throw InvalidCss();
    }

    private static bool IsAllowed(ReadOnlySpan<char> selector, CssProperty property, ReadOnlySpan<char> value) =>
        property switch
        {
            CssProperty.Color or CssProperty.BackgroundColor => HexColor().IsMatch(value),
            CssProperty.FontFamily when selector is "body" => value is "system-ui" or "sans-serif" or "serif" or "monospace",
            _ => false
        };

    private static InvalidDataException InvalidCss() => new("The theme contains unsupported CSS.");

    [Flags]
    private enum CssProperty { None = 0, Color = 1, BackgroundColor = 2, FontFamily = 4 }

    [GeneratedRegex(@"([^{}]+)\{([^{}]*)\}", RegexOptions.NonBacktracking | RegexOptions.CultureInvariant)]
    private static partial Regex RulePattern();

    [GeneratedRegex(@"\A#(?:[A-Fa-f0-9]{3}|[A-Fa-f0-9]{6})\z",
        RegexOptions.NonBacktracking | RegexOptions.CultureInvariant)]
    private static partial Regex HexColor();
}
