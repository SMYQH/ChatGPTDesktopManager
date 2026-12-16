using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ManagerVisualTests;

namespace ChatGPTDesktopManager.Windows.Tests;

// Read only the two required stylesheets from the local Store app. No archive extraction,
// official JavaScript, account data, Electron startup or persistent copies of the styles.
// Read the static startup document separately for a final navigation with scripts disabled.
internal sealed record InstalledStyles(string Css, string StickyClass, string BaseHash, string HeaderHash,
    string StartupHtml, string StartupHash)
{
    internal static InstalledStyles Read(InstalledPackage package)
    {
        using var file = new FileStream(Path.Combine(package.AppDirectory, "resources", "webview.asar"),
            FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return Read(file);
    }

    internal static InstalledStyles Read(Stream file)
    {
        using var reader = new BinaryReader(file, Encoding.UTF8, leaveOpen: true);
        var prefix = reader.ReadInt32();
        var header = reader.ReadInt32();
        var payload = reader.ReadInt32();
        var length = reader.ReadInt32();
        if (prefix != 4 || header is < 8 or > 16 * 1024 * 1024 || payload != header - 4 ||
            length < 2 || length > header - 8 || header - 8 - length > 3 || header > file.Length - 8)
            throw new InvalidDataException("Unexpected ChatGPT webview archive header.");
        using var document = JsonDocument.Parse(reader.ReadBytes(length));
        static JsonElement Entry(JsonElement parent, string name) => parent.GetProperty("files").GetProperty(name);
        var webview = Entry(document.RootElement, "webview");
        var assets = Entry(webview, "assets");
        static IEnumerable<JsonElement> Sheets(JsonElement folder) =>
            folder.GetProperty("files").EnumerateObject().Where(item => item.Name.EndsWith(".css", StringComparison.Ordinal))
                .Select(item => item.Value);
        var budget = 32 * 1024 * 1024;
        (string Text, string Hash) Load(JsonElement entry, int limit = 6 * 1024 * 1024)
        {
            var size = entry.GetProperty("size").GetInt32();
            if (size <= 0 || size > Math.Min(budget, limit) || entry.TryGetProperty("unpacked", out _) ||
                entry.TryGetProperty("link", out _) ||
                !long.TryParse(entry.GetProperty("offset").GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out var offset) ||
                offset > file.Length - header - 8 - size)
                throw new InvalidDataException("Invalid or unsupported ChatGPT webview entry.");
            budget -= size;
            file.Position = 8L + header + offset;
            var bytes = reader.ReadBytes(size);
            var hash = Convert.ToHexString(SHA256.HashData(bytes));
            var integrity = entry.GetProperty("integrity");
            if (bytes.Length != size || integrity.GetProperty("algorithm").GetString() != "SHA256" ||
                !hash.Equals(integrity.GetProperty("hash").GetString(), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("ChatGPT webview entry integrity check failed.");
            return (new UTF8Encoding(false, true).GetString(bytes), hash);
        }

        // The startup page is served verbatim to a private WebView with all scripts and subresources blocked.
        var (startup, startupHash) = Load(Entry(webview, "index.html"), 256 * 1024);
        if (!startup.Contains("data-startup-surface", StringComparison.Ordinal))
            throw new InvalidDataException("ChatGPT startup surface changed. Recheck the current package.");
        var (main, mainHash) = Load(Sheets(assets).Single());
        foreach (var marker in new[] { "[data-theme=light]", "[data-theme=dark]", "--color-surface:",
                     "[data-app-action-sidebar-thread-selected=true]", "[data-user-message-bubble]", ".bg-composer-primary{" })
            if (!main.Contains(marker, StringComparison.Ordinal))
                throw new InvalidDataException("ChatGPT theme selectors changed. Recheck the current package.");

        var headerSelector = new Regex(@"\.(shell-[a-zA-Z0-9_-]{1,96})\[data-sticky\]::?before\{[^}]{0,1024}var\(--color-surface\)",
            RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
        foreach (var entry in Sheets(Entry(assets, "async")))
        {
            var (css, hash) = Load(entry);
            var match = headerSelector.Match(css);
            if (match.Success)
                return new(main + "\n" + css, match.Groups[1].Value, mainHash, hash, startup, startupHash);
        }
        throw new InvalidDataException("ChatGPT sticky header style changed. Recheck the current package.");
    }
}
