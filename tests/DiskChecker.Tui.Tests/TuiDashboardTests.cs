using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using DiskChecker.Core.Interfaces;
using DiskChecker.Core.Models;
using DiskChecker.TUI.App;
using DiskChecker.TUI.Services;
using DiskChecker.Tui.Tests.Support;
using Terminal.Gui.Drawing;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;
using Xunit;

namespace DiskChecker.Tui.Tests;

public sealed class TuiDashboardTests
{
    [Theory]
    [InlineData(60, false, 60, 60)]
    [InlineData(99, false, 99, 99)]
    [InlineData(100, true, 33, 67)]
    [InlineData(160, true, 40, 120)]
    public void Layout_RespondsToTerminalWidthBreakpoints(int width, bool wide, int nav, int content)
    {
        Assert.Equal(wide, TuiDashboardLayout.IsWide(width));
        var columns = TuiDashboardLayout.ComputeColumns(width);
        Assert.Equal(nav, columns.NavigationColumns);
        Assert.Equal(content, columns.ContentColumns);
        if (wide)
            Assert.Equal(width, columns.NavigationColumns + columns.ContentColumns);
        else
            Assert.Equal(columns.NavigationColumns, columns.ContentColumns);
    }

    [Fact]
    public void Theme_MapsDarkLightHighContrastAndMonochromeToTerminalColors()
    {
        var dark = TuiGuiTheme.FromTheme(TuiThemeVariant.Dark, TuiColorMode.TrueColor);
        var light = TuiGuiTheme.FromTheme(TuiThemeVariant.Light, TuiColorMode.TrueColor);
        var contrast = TuiGuiTheme.FromTheme(TuiThemeVariant.HighContrast, TuiColorMode.Ansi16);
        var mono = TuiGuiTheme.FromTheme(TuiThemeVariant.Dark, TuiColorMode.Monochrome);

        Assert.Equal(ColorName16.Black, dark.Background);
        Assert.Equal(ColorName16.White, dark.Foreground);
        Assert.Equal(ColorName16.White, light.Background);
        Assert.Equal(ColorName16.Black, light.Foreground);
        Assert.Equal(ColorName16.BrightCyan, contrast.Accent);
        Assert.Equal(ColorName16.BrightRed, contrast.Danger);
        Assert.Equal(ColorName16.Black, mono.Background);
        Assert.Equal(ColorName16.White, mono.Danger);
        var scheme = TuiGuiTheme.ToTerminalScheme(dark);
        Assert.NotEqual(default, scheme.Normal);
    }

    [Fact]
    public void Model_BuildsRowsFromRealDriveFieldsWithoutInventingMeasurements()
    {
        var drives = new[]
        {
            new CoreDriveInfo
            {
                Name = "Synthetic SSD", Path = "/dev/synth0", TotalSize = 1024L * 1024 * 1024,
                SerialNumber = "SYNTH-001", IsSystemDisk = true, SupportsSmart = true
            },
            new CoreDriveInfo
            {
                Name = "", Model = "Fallback Model", Path = "/dev/synth1", TotalSize = 0,
                SerialNumber = null, SupportsSmart = false, IsRemovable = true
            }
        };

        var rows = TuiDashboardModel.BuildRows(drives, "system");

        Assert.Equal(2, rows.Count);
        Assert.Equal("Synthetic SSD", rows[0].Name);
        Assert.Contains("system", rows[0].Flags);
        Assert.Equal("SYNTH-001", rows[0].Serial);
        Assert.Equal("Fallback Model", rows[1].Name);
        Assert.Equal("N/A", rows[1].Serial);
        Assert.Contains("no SMART", rows[1].Flags);
        Assert.Contains("removable", rows[1].Flags);
        Assert.All(rows, row => Assert.False(string.IsNullOrWhiteSpace(row.Capacity)));
    }

    [Fact]
    public void Detail_FormatsRealMetadataAndNeverInventsMissingMeasurements()
    {
        using var harness = TestHarness.Create(language: "en");
        var drive = new CoreDriveInfo
        {
            Name = "Synthetic SSD",
            Path = "/dev/synth0",
            TotalSize = 1024L * 1024 * 1024,
            SerialNumber = null,
            FirmwareVersion = null,
            BusType = CoreBusType.Usb,
            SupportsSmart = false,
            IsRemovable = true,
            IsSolidState = true
        };

        var detail = TuiDashboardModel.FormatDetail(drive, harness.Context);

        Assert.Contains("Name: Synthetic SSD", detail);
        Assert.Contains("Path: /dev/synth0", detail);
        Assert.Contains("Capacity: 1.0 GB", detail);
        Assert.Contains("Interface: USB", detail);
        Assert.Contains("Serial: N/A", detail);
        Assert.Contains("Firmware: N/A", detail);
        Assert.Contains("SMART: no", detail);
        Assert.Contains("Volumes: 0", detail);
        Assert.Contains("removable, SSD", detail);
        Assert.DoesNotContain("MB/s", detail);
        Assert.DoesNotContain("°C", detail);
        Assert.Contains("No disk", TuiDashboardModel.FormatDetail(null, harness.Context));
    }

    [Fact]
    public void Detail_IncludesRealSmartDataAndUsesNAWhenValuesAreMissing()
    {
        using var harness = TestHarness.Create(language: "en");
        var drive = new CoreDriveInfo
        {
            Name = "Synthetic SSD",
            Path = "/dev/synth0",
            TotalSize = 1024L * 1024 * 1024,
            SupportsSmart = true
        };
        var smart = new SmartaData
        {
            Temperature = 37,
            PowerOnHours = 1234,
            IsHealthy = true,
            IsFailing = false
        };

        var detail = TuiDashboardModel.FormatDetail(drive, harness.Context, smart);
        var missing = TuiDashboardModel.FormatDetail(drive, harness.Context,
            new SmartaData { Temperature = null, PowerOnHours = null, IsHealthy = true });
        var unavailable = TuiDashboardModel.FormatDetail(drive, harness.Context, null);

        Assert.Contains("SMART: yes", detail);
        Assert.Contains("Temperature: 37°C", detail);
        Assert.Contains("Health: healthy", detail);
        Assert.Contains("Power-on: 1234 h", detail);
        Assert.Contains("Temperature: N/A", missing);
        Assert.Contains("Power-on: N/A", missing);
        Assert.DoesNotContain("0°C", missing);
        Assert.Contains("SMART data: unavailable", unavailable);
        Assert.DoesNotContain("Temperature:", unavailable);
    }

    [Fact]
    public void ActionFrameBodyLeavesButtonsFocusableAndUsesFlatSingleBorder()
    {
        var frame = new FrameView { Title = "Actions", X = 0, Y = 0, Width = 40, Height = 5 };
        var body = TuiGuiLayout.CreateBody(frame);
        var button = new Button { X = 1, Y = 0, Text = "Open" };
        body.Add(button);

        Assert.True(frame.CanFocus);
        Assert.True(button.CanFocus);
        Assert.Equal(TabBehavior.TabStop, frame.TabStop);
        Assert.Same(frame, button.SuperView);
        Assert.Equal(LineStyle.Single, frame.BorderStyle);
        Assert.Equal(new Thickness(1), frame.Border.Thickness);
        Assert.Equal(BorderSettings.Title, frame.Border.Settings);
        Assert.Equal(ShadowStyles.None, Button.DefaultShadow);
        Assert.Equal(ShadowStyles.None, button.ShadowStyle);
    }

    [Fact]
    public void KeyboardHintsMentionDiskSelectionAndActions()
    {
        using var harness = TestHarness.Create(language: "cs");
        string hint = harness.Context.L("Tui.Dashboard.Hint");
        string keys = harness.Context.L("Tui.Dashboard.HintKeys");
        Assert.Contains("F6", hint);
        Assert.Contains("výběr", hint);
        Assert.Contains("Tab", keys);
    }

    [Fact]
    public void CommandPaletteFiltersScreensByLabelOrIdWithoutDiacritics()
    {
        var entries = new[]
        {
            new TuiCommandPaletteEntry("disks", "💾 Výběr disku"),
            new TuiCommandPaletteEntry("safe", "🛡 Bezpečný destruktivní test"),
            new TuiCommandPaletteEntry("settings", "⚙ Nastavení"),
            new TuiCommandPaletteEntry("about", "ℹ O aplikaci")
        };

        Assert.Equal(4, TuiCommandPalette.Filter(entries, "  ").Count);
        Assert.Single(TuiCommandPalette.Filter(entries, "nast"), e => e.Id == "settings");
        Assert.Single(TuiCommandPalette.Filter(entries, "NASTAVENI"), e => e.Id == "settings");
        Assert.Single(TuiCommandPalette.Filter(entries, "safe"), e => e.Id == "safe");
        Assert.Single(TuiCommandPalette.Filter(entries, "bezpecny"), e => e.Id == "safe");
        Assert.Empty(TuiCommandPalette.Filter(entries, "xyz"));
    }

    [Fact]
    public void Shortcuts_MapCtrlPToCommandPalette()
    {
        var key = Terminal.Gui.Drivers.KeyCode.P | Terminal.Gui.Drivers.KeyCode.CtrlMask;
        Assert.Equal(TuiDashboardShortcut.CommandPalette, TuiDashboardShortcuts.Map(key));
    }

    [Fact]
    public void Shortcuts_MapF5RefreshAndEscapeExit()
    {
        Assert.Equal(TuiDashboardShortcut.Refresh, TuiDashboardShortcuts.Map(Terminal.Gui.Drivers.KeyCode.F5));
        Assert.Equal(TuiDashboardShortcut.Exit, TuiDashboardShortcuts.Map(Terminal.Gui.Drivers.KeyCode.Esc));
        Assert.Equal(TuiDashboardShortcut.None, TuiDashboardShortcuts.Map(Terminal.Gui.Drivers.KeyCode.Enter));
    }

    [Fact]
    public void AsciiFallbackUsesPlainDashboardGlyphsAndSeparators()
    {
        using var harness = TestHarness.Create(language: "en");
        var drive = new CoreDriveInfo
        {
            Name = "Synthetic SSD", Path = "/dev/synth0", TotalSize = 1024L * 1024 * 1024,
            SupportsSmart = true, IsSystemDisk = true, IsRemovable = true, IsSolidState = true
        };

        Assert.Equal(" | ", TuiDashboardFormats.Separator(unicode: false));
        Assert.Equal("*", TuiDashboardFormats.StatusDot(unicode: false));
        Assert.Equal(" - ", TuiDashboardFormats.TitleSeparator(unicode: false));
        Assert.Equal(" · ", TuiDashboardFormats.Separator(unicode: true));

        var asciiDetail = TuiDashboardModel.FormatDetail(drive, harness.Context, smart: null, unicode: false);
        var unicodeDetail = TuiDashboardModel.FormatDetail(drive, harness.Context, smart: null, unicode: true);
        Assert.Contains(" | ", asciiDetail);
        Assert.DoesNotContain(" · ", asciiDetail);
        Assert.Contains(" · ", unicodeDetail);
    }

    [Fact]
    public void SelectionSyncKeepsCardWhenSameDiskAndSwitchesOnDifferentDisk()
    {
        using var harness = TestHarness.Create();
        var first = new CoreDriveInfo { Name = "First", Path = "/dev/synth0", TotalSize = 1000 };
        var second = new CoreDriveInfo { Name = "Second", Path = "/dev/synth1", TotalSize = 2000 };

        TuiDashboardModel.SynchronizeSelection(harness.Context, first);
        harness.Context.Selection.SelectedDiskCardId = 42;
        TuiDashboardModel.SynchronizeSelection(harness.Context, first);
        Assert.Equal(42, harness.Context.Selection.SelectedDiskCardId);

        TuiDashboardModel.SynchronizeSelection(harness.Context, second);
        Assert.Same(second, harness.Context.Selection.SelectedDisk);
        Assert.Equal("Second", harness.Context.Selection.SelectedDiskDisplayName);
        Assert.Null(harness.Context.Selection.SelectedDiskCardId);
    }

    [Fact]
    public void DashboardPreservesSelectedDiskAndSupportsKeyboardFocusShortcuts()
    {
        var drives = new[]
        {
            new CoreDriveInfo { Name = "First", Path = "/dev/synth0" },
            new CoreDriveInfo { Name = "Second", Path = "/dev/synth1" },
            new CoreDriveInfo { Name = "Third", Path = "/dev/synth2" }
        };

        Assert.Equal(1, TuiDashboardModel.ResolveSelectedDiskIndex(drives, "/dev/synth1"));
        Assert.Equal(2, TuiDashboardModel.ResolveSelectedDiskIndex(drives, "/DEV/SYNTH2"));
        Assert.Equal(0, TuiDashboardModel.ResolveSelectedDiskIndex(drives, "/dev/missing"));
        Assert.Equal(0, TuiDashboardModel.ResolveSelectedDiskIndex(drives, null));
        Assert.Equal(-1, TuiDashboardModel.ResolveSelectedDiskIndex(Array.Empty<CoreDriveInfo>(), "/dev/x"));
        Assert.Equal(TuiDashboardShortcut.FocusDisks, TuiDashboardShortcuts.Map(Terminal.Gui.Drivers.KeyCode.F6));
        Assert.Equal(TuiDashboardShortcut.ToggleTheme, TuiDashboardShortcuts.Map(Terminal.Gui.Drivers.KeyCode.F2));
    }

    [Fact]
    public void Options_ParseClassicFlag()
    {
        var options = TuiOptions.Parse(new[] { "--classic" });
        Assert.True(options.ClassicUi);
        Assert.Contains("--classic", TuiOptions.HelpText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TuiDiskCache_ConcurrentCallersShareSingleRefresh()
    {
        var detection = new BlockingDetectionService();
        var cache = new TuiDiskCache(detection);
        var first = cache.GetDrivesAsync();
        await detection.Started.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        var second = cache.GetDrivesAsync();
        await Task.Delay(75, TestContext.Current.CancellationToken);

        Assert.False(second.IsCompleted);
        detection.Release.SetResult(new[] { new CoreDriveInfo { Path = "/dev/synth" } });
        Assert.Single(await first.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
        Assert.Single(await second.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
        Assert.Equal(1, detection.Calls);
    }

    [Fact]
    public void NavigationLabelsAvoidVariationSelectorsThatBreakTerminalGuiWidth()
    {
        using var cs = TestHarness.Create(language: "cs");
        using var en = TestHarness.Create(language: "en");
        using var ar = TestHarness.Create(language: "ar");

        foreach (var harness in new[] { cs, en, ar })
        {
            var state = TuiDashboardModel.Create(harness.Context, Array.Empty<CoreDriveInfo>(), "ready");
            Assert.All(state.Navigation, entry =>
            {
                Assert.DoesNotContain("\uFE0F", entry.Label, StringComparison.Ordinal);
                Assert.False(string.IsNullOrWhiteSpace(entry.Label));
            });
        }
    }

    [Fact]
    public void TerminalTextNormalizationStripsVariationSelectorsOnly()
    {
        Assert.Equal("🛡 Bezpečný destr.", TuiGuiText.ForTerminal("🛡️ Bezpečný destr."));
        Assert.Equal("↩ Back", TuiGuiText.ForTerminal("↩️ Back"));
        Assert.Equal("plain text", TuiGuiText.ForTerminal("plain text"));
        Assert.Null(TuiGuiText.ForTerminal(null));
    }

    private sealed class BlockingDetectionService : IDiskDetectionService
    {
        public int Calls;
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<IReadOnlyList<CoreDriveInfo>> Release { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<IReadOnlyList<CoreDriveInfo>> GetDrivesAsync(CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref Calls);
            Started.TrySetResult();
            return Release.Task;
        }

        public Task<CoreDriveInfo?> GetDriveAsync(string path, CancellationToken cancellationToken = default) =>
            Task.FromResult<CoreDriveInfo?>(null);

        public Task<(int? SpeedMbps, string? Description)> DetectConnectionSpeedAsync(
            string devicePath, CoreBusType busType, CancellationToken cancellationToken = default) =>
            Task.FromResult<(int?, string?)>((null, null));
    }
}
