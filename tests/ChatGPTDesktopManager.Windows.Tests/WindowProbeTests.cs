using System.Reflection;
using System.Reflection.PortableExecutable;
using System.Windows;
using System.Windows.Automation;
using WindowProbe;
using AutomationCondition = System.Windows.Automation.Condition;

namespace ChatGPTDesktopManager.Windows.Tests;

public sealed class WindowProbeTests
{
    private const string Source = "b321e81fcd05373b09eff797d050560724673693af7bdb6082dc9f1129a47af0";
    private const string Commit = "d31107cc27365abb5fc1fa19be1dce948dc9cc2d";
    private static readonly Guid Desktop = Guid.NewGuid();
    private static readonly Target Manager = new(123, 456, @"C:\test\manager.exe", DateTimeOffset.UnixEpoch, Source, "1");
    private static readonly Binding Pair = new(Manager, Manager with { Pid = 789, Hwnd = 222 }, @"C:\test\test-data",
        Desktop, Source, true);
    private static readonly Request Saved = new(Pair, true, Source, Commit, "0.2.4", "x64", false, [], false, false, 1);

    [Theory]
    [InlineData("x64", Machine.Amd64, Machine.Arm64)]
    [InlineData("ARM64", Machine.Arm64, Machine.Amd64)]
    [InlineData("arm64", Machine.Arm64, Machine.I386)]
    public void A_matching_version_stamp_cannot_substitute_for_the_target_architecture(
        string platform, Machine expected, Machine different)
    {
        var request = Saved with { Platform = platform };
        Guard.CheckVersion(request, request.Version + "+" + Commit);
        Guard.CheckPlatform(request, expected);
        Assert.Throws<Unavailable>(() => Guard.CheckPlatform(request, different));
    }

    [Fact]
    public void Solution_tests_use_the_same_probe_configuration_as_the_headed_runner()
    {
        var suite = typeof(WindowProbeTests).Assembly.GetCustomAttribute<AssemblyConfigurationAttribute>();
        var probe = typeof(Guard).Assembly.GetCustomAttribute<AssemblyConfigurationAttribute>();
        Assert.NotNull(suite);
        Assert.NotNull(probe);
        Assert.Equal(suite.Configuration, probe.Configuration);
    }

    [Fact]
    public void Reuse_requires_a_complete_dedicated_binding_and_unchanged_source()
    {
        Guard.Validate(Saved);
        foreach (var bad in new[] { Pair with { Dedicated = false }, Pair with { Manager = Manager with { Started = null } },
                     Pair with { ChatGpt = Manager }, Pair with { Desktop = Guid.Empty }, Pair with { Source = "old" },
                     Pair with { DataDirectory = "" }, Pair with { Manager = null! },
                     Pair with { ChatGpt = Pair.ChatGpt with { ImageHash = new string('z', 64) } },
                     Pair with { ChatGpt = Pair.ChatGpt with { ImageHash = null } } })
            Assert.Throws<Unavailable>(() => Guard.Validate(Saved with { Windows = bad }));
    }

    [Fact]
    public void Only_a_registered_install_can_bind_the_installed_data_directory()
    {
        const string installed = @"C:\Program Files\ChatGPT Desktop Manager";
        Assert.Equal(@"D:\portable\test-data", Guard.DataDirectory(@"D:\portable", installed,
            () => throw new InvalidOperationException("Portable binding must not read installer registration.")));
        Assert.Throws<Unavailable>(() => Guard.DataDirectory(installed, installed, () => null));
        Assert.Throws<Unavailable>(() => Guard.DataDirectory(installed, installed, () => @"D:\other"));
        Assert.Equal(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ChatGPTDesktopManager"),
            Guard.DataDirectory(installed, installed, () => installed.ToUpperInvariant()));
    }

    [Fact]
    public void Manager_inventory_includes_known_controls_across_roles_without_querying_chat_ids()
    {
        // Evaluate the provider filter in memory. No AutomationElement or desktop is accessed.
        static bool Matches(AutomationCondition filter, ControlType role, string? id) => filter switch
        {
            OrCondition any => any.GetConditions().Any(term => Matches(term, role, id)),
            PropertyCondition term when term.Property == AutomationElement.ControlTypeProperty =>
                Equals(term.Value, role.Id),
            PropertyCondition term when term.Property == AutomationElement.AutomationIdProperty && id is not null =>
                Equals(term.Value, id),
            _ => throw new InvalidOperationException("Unexpected property query.")
        };

        var manager = Inspection.InventoryFilter(["PackageProgress", "WallpaperPreview", "WarningViewport"]);
        Assert.True(Matches(manager, ControlType.ProgressBar, "PackageProgress"));
        Assert.True(Matches(manager, ControlType.Image, "WallpaperPreview"));
        Assert.True(Matches(manager, ControlType.Pane, "WarningViewport"));
        Assert.False(Matches(manager, ControlType.Image, "Unlisted"));
        Assert.True(Matches(manager, ControlType.Button, "Unlisted"));

        var chat = Inspection.InventoryFilter(null);
        Assert.True(Matches(chat, ControlType.Button, null));
        Assert.False(Matches(chat, ControlType.Image, null));
    }

    [Fact]
    public void A_control_needs_positive_visible_area_before_reporting_or_scrolling()
    {
        var bounds = new Rect(20, 40, 400, 300);
        Assert.False(Inspection.HasVisibleArea(new Rect(60, 88, 0, 40), bounds, false));
        Assert.False(Inspection.HasVisibleArea(new Rect(200, 220, 32, 0), bounds, false));
        Assert.False(Inspection.HasVisibleArea(new Rect(420, 96, 8, 15), bounds, false));
        Assert.False(Inspection.HasVisibleArea(new Rect(50, 20, 80, 20), bounds, false));
        Assert.False(Inspection.HasVisibleArea(bounds, bounds, true));
        Assert.False(Inspection.HasVisibleArea(Rect.Empty, bounds, false));
        Assert.True(Inspection.HasVisibleArea(new Rect(419, 96, 8, 15), bounds, false));
        Assert.True(Inspection.HasVisibleArea(bounds, bounds, false));
    }

    [Fact]
    public void Warning_spacing_uses_device_independent_pixels_at_high_dpi()
    {
        var bar = new Rect(0, 0, 800, 300);
        var first = new Rect(60, 204, 218, 72);
        var last = new Rect(296, 204, 480, 72);
        Assert.Equal(24, WarningLayout.Measure(1, bar, first, last).RightDip);
        Assert.Throws<InvalidDataException>(() => WarningLayout.Measure(2, bar, first, last));
        var boundary = WarningLayout.Measure(2, new Rect(0, 0, 806, 306), first, last);
        Assert.Equal(new WarningLayout(15, 15, 9, false), boundary);
    }

    [Fact]
    public void Warning_measurements_require_visible_actions_and_keep_spacing_failures()
    {
        var bar = new Rect(10, 10, 400, 180);
        var first = new Rect(35, 120, 110, 36);
        var last = new Rect(154, 120, 185, 36);
        Finding Read(Rect action, Rect viewport, bool offscreen = false) =>
            Inspection.Observe("Warning layout", () => Inspection.MeasureWarning(1, bar, first, action, viewport, offscreen));

        Assert.Equal("Passed", Read(last, bar).Outcome);
        Assert.Equal("Failed", Read(new Rect(147, 120, 185, 36), bar).Outcome);
        Assert.Equal("Skipped", Read(last, new Rect(0, 0, 500, 150)).Outcome);
        Assert.Equal("Skipped", Read(last, bar, offscreen: true).Outcome);
        Assert.Equal("Skipped", Read(new Rect(154, 120, 0, 36), bar).Outcome);
    }

    [Fact]
    public void A_lost_scroll_pattern_cannot_verify_position_or_restoration()
    {
        Assert.True(Inspection.AtPosition(99.5, 100));
        Assert.False(Inspection.AtPosition(50, 100));
        foreach (var invalid in new[] { double.NaN, double.PositiveInfinity, -1, 101 })
            Assert.Throws<Unavailable>(() => Inspection.AtPosition(invalid, 0));
    }

    [Fact]
    public void Only_the_WinUI_fixture_can_report_rendering_unavailable_by_exit_code()
    {
        Assert.Equal(0, VisualRunner.ClassifyExit("webview", 0));
        Assert.Equal(1, VisualRunner.ClassifyExit("webview", 2));
        Assert.Equal(1, VisualRunner.ClassifyExit("installed-webview", 2));
        Assert.Equal(2, VisualRunner.ClassifyExit("installed-en-US", 2));
        Assert.Equal(2, VisualRunner.ClassifyExit("zh-Hans", 2));
        Assert.Equal(1, VisualRunner.ClassifyExit("en-US", 1));
    }

    [Fact]
    public void Recycled_handles_pids_and_executables_fail_revalidation()
    {
        Guard.VerifyIdentity(Manager, Manager);
        foreach (var replacement in new[] { Manager with { Pid = 124 }, Manager with { Hwnd = 457 },
                     Manager with { Started = DateTimeOffset.UnixEpoch.AddTicks(1) }, Manager with { Path = "other.exe" },
                     Manager with { ImageHash = "changed" }, Manager with { Version = "different" } })
            Assert.Throws<Unavailable>(() => Guard.VerifyIdentity(Manager, replacement));
    }

    [Fact]
    public void Current_unknown_and_different_desktops_are_ineligible()
    {
        Guard.CheckDesktop(Desktop, false, Guid.Empty);
        Guard.CheckDesktop(Desktop, false, Desktop);
        Assert.Throws<Unavailable>(() => Guard.CheckDesktop(Desktop, true, Desktop));
        Assert.Throws<Unavailable>(() => Guard.CheckDesktop(Guid.Empty, false, Guid.Empty));
        Assert.Throws<Unavailable>(() => Guard.CheckDesktop(Guid.NewGuid(), false, Desktop));
    }

    [Fact]
    public void An_uncommitted_source_change_invalidates_a_release_build_at_the_same_version()
    {
        var clean = "0.2.4+" + Commit;
        Guard.CheckVersion(Saved, clean);
        Assert.Throws<Unavailable>(() => Guard.CheckVersion(Saved, "0.2.3+" + Commit));
        Assert.Throws<Unavailable>(() => Guard.CheckVersion(Saved, "0.2.4+" + new string('8', 40)));
        var dirty = Saved with { Modified = true };
        Assert.Throws<Unavailable>(() => Guard.CheckVersion(dirty, clean));
        var testBuild = $"0.2.4+test.{Source}.{Commit}";
        Guard.CheckVersion(dirty, testBuild);
        Assert.Throws<Unavailable>(() => Guard.CheckVersion(dirty with { Source = "stale" }, testBuild));
    }

    [Fact]
    public void A_fresh_capture_needs_nonblank_pixels_and_a_reversible_visual_change()
    {
        var pixels = Enumerable.Range(0, 4096).Select(n => (n % 256) * 0x010101).ToArray();
        var original = new Frame(800, 600, pixels);
        var moved = new Frame(800, 600, pixels.Reverse().ToArray());
        Frame.VerifyChange(original, moved, original);
        foreach (var blank in new[] { 0, 0xffffff, 0x444444 })
            Assert.Throws<Unavailable>(() => Frame.VerifyChange(original,
                new Frame(800, 600, Enumerable.Repeat(blank, 4096).ToArray()), original));
        Assert.Throws<Unavailable>(() => Frame.VerifyChange(original, original, original));
        Assert.Throws<Unavailable>(() => Frame.VerifyChange(original, moved, moved));
        Assert.Throws<Unavailable>(() => Frame.VerifyChange(original, new Frame(812, 600, pixels), original));
    }

    [Fact]
    public void Losing_the_desktop_or_provider_never_masks_an_earlier_failure()
    {
        Finding[] observed =
        [
            new("Window binding", "Passed", Data: new { Pid = 123 }),
            new("Warning layout", "Failed", "Invalid spacing.")
        ];
        var interrupted = WindowProbe.Program.Interrupted(observed, "Target disappeared.").ToArray();
        Assert.Equal(7, interrupted.Length);
        Assert.Equal(observed[1], Assert.Single(interrupted, f => f.Outcome == "Failed"));
        Assert.All(interrupted.Where(f => f.Outcome != "Failed"), f =>
        {
            Assert.Equal("NotRun", f.Outcome);
            Assert.Null(f.Data);
        });
    }

    [Fact]
    public void Unavailable_providers_cannot_pass_and_layout_failures_cannot_be_skipped()
    {
        Assert.Equal("Passed", Inspection.Observe("synthetic", () => 1).Outcome);
        Assert.Equal("Skipped", Inspection.Observe("synthetic", () => throw new Unavailable("suspended")).Outcome);
        Assert.Equal("Failed", Inspection.Observe("synthetic", () => throw new InvalidDataException("gap")).Outcome);
        var error = Inspection.Observe("synthetic", () => throw new UnauthorizedAccessException("Private text"));
        Assert.DoesNotContain("Private", error.Reason, StringComparison.Ordinal);
    }
}
