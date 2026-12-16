using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ChatGPTDesktopManager.Core.Appearance;
using ChatGPTDesktopManager.Windows.Appearance;

namespace ChatGPTDesktopManager.Windows.Tests;

[CollectionDefinition(nameof(ManagerWorkloadTests), DisableParallelization = true)]
public sealed class ManagerWorkloadCollection;

[Collection(nameof(ManagerWorkloadTests))]
public sealed class ManagerWorkloadTests
{
    [Fact]
    public void Palette_only_request_stays_below_large_object_size_including_temporary_buffers() =>
        MeasurePaletteEncoding(TestContext.Current.CancellationToken);

    private static object MeasurePaletteEncoding(CancellationToken token)
    {
        var theme = ValidatedTheme.FromPalette(ThemePalette.Tidepool);
        ReadOnlyMemory<byte> Build() => LoopbackCdpConnection.WriteStyleRequest(7, "fixture",
            writer => WallpaperStyle.WriteCss(theme, writer, token), 0, requireSurface: true);

        _ = Build();
        var start = GC.GetAllocatedBytesForCurrentThread();
        var request = Build();
        var allocated = GC.GetAllocatedBytesForCurrentThread() - start;
        Assert.True(allocated < 85_000, $"Allocated {allocated} bytes to build {request.Length} bytes of CSS JSON.");
        using var document = JsonDocument.Parse(request);
        var css = document.RootElement.GetProperty("params").GetProperty("text").GetString();
        Assert.Contains("--desktop-manager-palette: tidepool", css, StringComparison.Ordinal);
        Assert.Contains("data-thread-scroll-footer", css, StringComparison.Ordinal);
        Assert.DoesNotContain("data:image/", css, StringComparison.Ordinal);
        return new { length = request.Length, allocatedBytes = allocated };
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public async Task Maximum_escaped_theme_css_does_not_force_a_second_buffer(bool usePalette, bool useImage)
    {
        var token = TestContext.Current.CancellationToken;
        using var noise = useImage ? WallpaperRenderingTests.CreateLargeWallpaperPng() : null;
        using var archive = new MemoryStream();
        var manifest = new ThemeManifest(1, "large", "Fixture", new string('\n', 8192), useImage ? "assets/image.png" : null);
        using (var zip = new ZipArchive(archive, ZipArchiveMode.Create, leaveOpen: true))
        {
            await using (var metadata = zip.CreateEntry("manifest.json").Open())
                await JsonSerializer.SerializeAsync(metadata, manifest, ThemeManifestJson.Default.ThemeManifest, token);
            if (noise is not null)
            {
                await using var entry = zip.CreateEntry(manifest.Wallpaper!, CompressionLevel.NoCompression).Open();
                await noise.CopyToAsync(entry, token);
            }
        }
        archive.Position = 0;
        var theme = await new SafeThemeArchiveImporter().ImportAsync(archive, token);
        if (usePalette)
            theme = theme.WithPalette(ThemePalette.Tidepool);
        var result = LoopbackCdpConnection.WriteStyleRequest(42, "fixture", writer =>
            WallpaperStyle.WriteCss(theme, writer, token), theme.WallpaperBytes.Length, requireSurface: usePalette);
        Assert.True(MemoryMarshal.TryGetArray(result, out var buffer));
        if (!useImage)
            Assert.True(buffer.Array!.Length < 85_000, $"Unexpected palette buffer size {buffer.Array.Length}.");
        Assert.InRange(buffer.Array!.Length, result.Length, result.Length + 64 * 1024);
        using var document = JsonDocument.Parse(result);
        Assert.StartsWith(manifest.Css, document.RootElement.GetProperty("params").GetProperty("text").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Import_preview_switch_and_serialize_wallpapers_without_retaining_open_files()
    {
        var token = TestContext.Current.CancellationToken;
        var scratch = Directory.CreateTempSubdirectory("manager-workload-");
        try
        {
            using var noise = WallpaperRenderingTests.CreateLargeWallpaperPng();
            using var uhd = CreateUhdImage();
            var importer = new SafeThemeArchiveImporter();
            var store = new LocalThemeStore(scratch.FullName, importer);
            using var host = Process.GetCurrentProcess();
            var before = Snapshot(host);
            var timer = Stopwatch.StartNew();
            var first = await importer.ImportWallpaperAsync(noise, "Large synthetic", token);
            var second = await importer.ImportWallpaperAsync(uhd, "4K synthetic", token);
            var importMs = timer.Elapsed.TotalMilliseconds;
            timer.Restart();
            await store.SaveAsync(first, token);
            await store.SaveAsync(second, token);
            var saveMs = timer.Elapsed.TotalMilliseconds;
            var themes = await store.ListAsync(token);
            Assert.Equal(2, themes.Count);
            var previews = new List<double>();
            var loads = new List<double>();
            for (var i = 0; i < 10; i++)
            {
                var theme = i % 2 == 0 ? first : second;
                timer.Restart();
                using var bitmap = await store.LoadPreviewAsync(theme.Manifest.Id, (600, 180), token);
                previews.Add(timer.Elapsed.TotalMilliseconds);
                Assert.NotNull(bitmap);
                Assert.InRange(bitmap.PixelWidth, 1, 600);
                Assert.InRange(bitmap.PixelHeight, 1, 180);
                timer.Restart();
                var loaded = await store.LoadAsync(theme.Manifest.Id, token);
                loads.Add(timer.Elapsed.TotalMilliseconds);
                Assert.True(loaded.WallpaperBytes.Span.SequenceEqual(theme.WallpaperBytes.Span));
            }

            var request = MeasureEncoding(first, token);
            var after = Snapshot(host);
            foreach (var file in scratch.EnumerateFiles())
            {
                using var exclusive = file.Open(FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                Assert.True(exclusive.Length > 0);
            }
            if (Environment.GetEnvironmentVariable("DESKTOP_MANAGER_TEST_METRICS") is { Length: > 0 } directory)
            {
                var output = Path.Combine(directory, "manager-workload.json");
                await using var file = new FileStream(output, FileMode.CreateNew, FileAccess.Write);
                await JsonSerializer.SerializeAsync(file, new
                {
                    scope = "Isolated testhost including runtime and codecs. No live manager, renderer, tray or GPU.",
                    before, after, importMs, saveMs, previewMs = previews, validatedLoadMs = loads, request,
                    paletteRequest = MeasurePaletteEncoding(token)
                }, cancellationToken: token);
            }
        }
        finally { scratch.Delete(recursive: true); }
    }

    private static object Snapshot(Process host)
    {
        host.Refresh();
        return new { stamp = Stopwatch.GetTimestamp(), frequency = Stopwatch.Frequency,
            cpuMs = host.TotalProcessorTime.TotalMilliseconds, host.WorkingSet64, host.PrivateMemorySize64, host.HandleCount };
    }

    private static object MeasureEncoding(ValidatedTheme theme, CancellationToken token)
    {
        ReadOnlyMemory<byte> Build() => LoopbackCdpConnection.WriteStyleRequest(1, "fixture",
            writer => WallpaperStyle.WriteCss(theme, writer, token), theme.WallpaperBytes.Length);
        var sample = Build();
        Assert.True(MemoryMarshal.TryGetArray(sample, out var buffer));
        Assert.InRange(buffer.Array!.Length, sample.Length, sample.Length + 64 * 1024);
        using (var document = JsonDocument.Parse(sample))
        {
            var css = document.RootElement.GetProperty("params").GetProperty("text").GetString();
            Assert.Contains(Convert.ToBase64String(theme.WallpaperBytes.Span), css);
        }

        var watch = new Stopwatch();
        var bytes = new long[12];
        var times = new double[bytes.Length];
        for (var i = 0; i < bytes.Length; i++)
        {
            var start = GC.GetAllocatedBytesForCurrentThread();
            watch.Restart();
            var result = Build();
            watch.Stop();
            bytes[i] = GC.GetAllocatedBytesForCurrentThread() - start;
            times[i] = watch.Elapsed.TotalMilliseconds;
            Assert.Equal(sample.Length, result.Length);
        }
        var tint = LoopbackCdpConnection.WriteStyleRequest(2, "fixture", writer => WallpaperStyle.WriteTint(65, writer), 0);
        Assert.True(tint.Length < 2048);
        return new { length = sample.Length, capacity = buffer.Array!.Length, allocatedBytes = bytes, buildMs = times,
            tintLength = tint.Length };
    }

    private static MemoryStream CreateUhdImage()
    {
        const int width = 3840, height = 2160;
        var pixels = new byte[width * height];
        for (var i = 0; i < pixels.Length; i++)
            pixels[i] = (byte)(i / width);
        var source = BitmapSource.Create(width, height, 96, 96, PixelFormats.Gray8, null, pixels, width);
        source.Freeze();
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(source));
        var stream = new MemoryStream();
        png.Save(stream);
        stream.Position = 0;
        return stream;
    }
}
