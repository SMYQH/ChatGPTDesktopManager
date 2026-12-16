using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ChatGPTDesktopManager.Windows.Tests;

public sealed class InstalledStylesTests
{
    [Fact]
    public void Reads_only_verified_styles_and_startup_markup_and_resolves_the_installed_sticky_class()
    {
        using var sample = Archive();
        var result = InstalledStyles.Read(sample);
        Assert.Equal("shell-test_22", result.StickyClass);
        Assert.DoesNotContain("doNotLoad", result.Css);
        Assert.Contains("data-startup-surface", result.StartupHtml);
        Assert.DoesNotContain("doNotLoad", result.StartupHtml);
        Assert.NotEqual(result.StartupHash, result.BaseHash);
        Assert.NotEqual(result.BaseHash, result.HeaderHash);
        Assert.Equal(64, result.BaseHash.Length);
    }

    [Theory]
    [InlineData("wrong startup digest")]
    [InlineData("oversized startup")]
    [InlineData("unsupported startup")]
    [InlineData("bad prefix")]
    [InlineData("large header")]
    [InlineData("bad size")]
    [InlineData("oversized sheet")]
    [InlineData("bad offset")]
    [InlineData("wrong digest")]
    [InlineData("invalid header selector")]
    [InlineData("wrong main surface")]
    public void Does_not_execute_or_fall_back_on_unverified_styles(string fault)
    {
        using var sample = Archive(fault);
        Assert.Throws<InvalidDataException>(() => InstalledStyles.Read(sample));
    }

    private static MemoryStream Archive(string? fault = null)
    {
        var main = Encoding.UTF8.GetBytes("[data-theme=light],[data-theme=dark]{--color-surface:white}" +
            "[data-app-action-sidebar-thread-selected=true],[data-user-message-bubble]{}" +
            (fault == "wrong main surface" ? "" : ".bg-composer-primary{}"));
        var page = Encoding.UTF8.GetBytes(".shell-test_22[data-sticky]:before{background:var(" +
            (fault == "invalid header selector" ? "--other" : "--color-surface") + ")}");
        var startup = Encoding.UTF8.GetBytes(fault == "unsupported startup" ? "<div></div>" : "<div data-startup-surface></div>");
        if (fault == "oversized startup")
            Array.Resize(ref startup, 256 * 1024 + 1);
        static object Entry(byte[] data, string offset, int size) => new
        {
            offset, size, integrity = new { algorithm = "SHA256", hash = Convert.ToHexString(SHA256.HashData(data)) }
        };
        var assets = new Dictionary<string, object>
        {
            ["bundle.css"] = Entry(main, fault == "bad offset" ? "-1" : "0",
                fault == "oversized sheet" ? int.MaxValue : main.Length),
            ["script.js"] = new { offset = "doNotLoad" },
            ["async"] = new { files = new Dictionary<string, object>
            {
                ["chunk.css"] = Entry(page, main.Length.ToString(System.Globalization.CultureInfo.InvariantCulture), page.Length)
            } }
        };
        var header = JsonSerializer.SerializeToUtf8Bytes(new { files = new
        {
            webview = new { files = new Dictionary<string, object>
            {
                ["index.html"] = Entry(startup, (main.Length + page.Length).ToString(System.Globalization.CultureInfo.InvariantCulture),
                    startup.Length),
                ["assets"] = new { files = assets }
            } }
        } });
        var length = (header.Length + 3) & ~3;
        var result = new MemoryStream();
        using var writer = new BinaryWriter(result, Encoding.UTF8, leaveOpen: true);
        writer.Write(fault == "bad prefix" ? 0 : 4);
        writer.Write(fault == "large header" ? int.MaxValue : length + 8);
        writer.Write(length + 4);
        writer.Write(fault == "bad size" ? -1 : header.Length);
        writer.Write(header);
        writer.Write(new byte[length - header.Length]);
        if (fault == "wrong digest")
            page[0]++;
        writer.Write(main);
        writer.Write(page);
        if (fault == "wrong startup digest")
            startup[0]++;
        writer.Write(startup);
        result.Position = 0;
        return result;
    }
}
