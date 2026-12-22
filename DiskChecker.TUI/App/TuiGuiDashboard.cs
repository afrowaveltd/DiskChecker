using System.Collections.ObjectModel;
using System.Globalization;
using System.Threading;
using DiskChecker.Core.Interfaces;
using DiskChecker.Core.Models;
using DiskChecker.TUI.Screens;
using DiskChecker.TUI.Services;
using Terminal.Gui.App;
using Terminal.Gui.Drawing;
using Terminal.Gui.Input;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;
using TgAttribute = Terminal.Gui.Drawing.Attribute;

namespace DiskChecker.TUI.App;

/// <summary>One row in the terminal dashboard's real disk inventory.</summary>
public sealed record TuiDashboardDisk(string Name, string Path, string Capacity, string Serial, string Flags);

/// <summary>Testable dashboard model built exclusively from detected OS data and UI state.</summary>
public sealed record TuiDashboardState(
    IReadOnlyList<CoreDriveInfo> Drives,
    IReadOnlyList<TuiDashboardDisk> Rows,
    IReadOnlyList<(string Id, string Label)> Navigation,
    string Status,
    string StatusDetail);

/// <summary>Responsive layout breakpoints shared by Terminal.Gui and tests.</summary>
public static class TuiDashboardLayout
{
    public const int WideBreakpoint = 100;
    public const int MinimumWidth = 60;

    public static bool IsWide(int width) => width >= WideBreakpoint;

    public static (int NavigationColumns, int ContentColumns) ComputeColumns(int width)
    {
        width = Math.Max(MinimumWidth, width);
        if (!IsWide(width))
            return (width, width);
        var navigation = Math.Clamp(width / 3, 28, 40);
        return (navigation, Math.Max(1, width - navigation));
    }
}

/// <summary>Keyboard shortcuts handled by the Terminal.Gui dashboard.</summary>
public enum TuiDashboardShortcut
{
    None,
    Refresh,
    Exit,
    CommandPalette,
    FocusDisks,
    ToggleTheme
}

/// <summary>One screen entry shown by the dashboard command palette / navigation filter.</summary>
public sealed record TuiCommandPaletteEntry(string Id, string Label);

/// <summary>Pure accent-insensitive filtering for the dashboard command palette.</summary>
public static class TuiCommandPalette
{
    public static IReadOnlyList<TuiCommandPaletteEntry> Filter(
        IReadOnlyList<TuiCommandPaletteEntry> entries, string? query)
    {
        if (entries == null || entries.Count == 0) return Array.Empty<TuiCommandPaletteEntry>();
        if (string.IsNullOrWhiteSpace(query)) return entries;

        var needle = Normalize(query);
        if (needle.Length == 0) return entries;

        return entries
            .Where(entry => Normalize(entry.Label).Contains(needle, StringComparison.Ordinal) ||
                            Normalize(entry.Id).Contains(needle, StringComparison.Ordinal))
            .ToArray();
    }

    private static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        var decomposed = value.Trim().ToLowerInvariant().Normalize(System.Text.NormalizationForm.FormD);
        var builder = new System.Text.StringBuilder(decomposed.Length);
        foreach (var ch in decomposed)
        {
            if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(ch) !=
                System.Globalization.UnicodeCategory.NonSpacingMark)
            {
                builder.Append(ch);
            }
        }
        return builder.ToString();
    }
}

/// <summary>Maps terminal key codes to dashboard actions (F5 = refresh, Esc = exit, Ctrl+P = palette).</summary>
public static class TuiDashboardShortcuts
{
    public static TuiDashboardShortcut Map(Terminal.Gui.Drivers.KeyCode keyCode)
    {
        var ctrlMask = Terminal.Gui.Drivers.KeyCode.CtrlMask;
        if ((keyCode & ctrlMask) != 0 && (keyCode & ~ctrlMask) == Terminal.Gui.Drivers.KeyCode.P)
            return TuiDashboardShortcut.CommandPalette;

        return keyCode switch
        {
            Terminal.Gui.Drivers.KeyCode.F5 => TuiDashboardShortcut.Refresh,
            Terminal.Gui.Drivers.KeyCode.F6 => TuiDashboardShortcut.FocusDisks,
            Terminal.Gui.Drivers.KeyCode.F2 => TuiDashboardShortcut.ToggleTheme,
            Terminal.Gui.Drivers.KeyCode.Esc => TuiDashboardShortcut.Exit,
            _ => TuiDashboardShortcut.None
        };
    }
}

/// <summary>Mapping of semantic theme variants to Terminal.Gui's 16/TrueColor names.</summary>
public sealed record TuiGuiColorScheme(
    ColorName16 Background,
    ColorName16 Foreground,
    ColorName16 Accent,
    ColorName16 Muted,
    ColorName16 Danger,
    ColorName16 FocusBackground);

public static class TuiGuiTheme
{
    public static TuiGuiColorScheme FromTheme(TuiThemeVariant variant, TuiColorMode mode)
    {
        if (mode == TuiColorMode.Monochrome)
            return new(ColorName16.Black, ColorName16.White, ColorName16.White, ColorName16.Gray,
                ColorName16.White, ColorName16.Gray);
        if (mode == TuiColorMode.Ansi16 || variant == TuiThemeVariant.HighContrast)
        {
            var highContrast = variant == TuiThemeVariant.HighContrast;
            return new(
                highContrast ? ColorName16.Black : ColorName16.Black,
                highContrast ? ColorName16.White : ColorName16.Gray,
                highContrast ? ColorName16.BrightCyan : ColorName16.BrightBlue,
                highContrast ? ColorName16.Gray : ColorName16.DarkGray,
                highContrast ? ColorName16.BrightRed : ColorName16.Red,
                highContrast ? ColorName16.BrightBlue : ColorName16.Blue);
        }

        return variant == TuiThemeVariant.Light
            ? new(ColorName16.White, ColorName16.Black, ColorName16.Blue, ColorName16.DarkGray,
                ColorName16.Red, ColorName16.Gray)
            : new(ColorName16.Black, ColorName16.White, ColorName16.BrightCyan, ColorName16.Gray,
                ColorName16.BrightRed, ColorName16.Blue);
    }

    public static Scheme ToTerminalScheme(TuiGuiColorScheme colors) => new()
    {
        Normal = new TgAttribute(colors.Foreground, colors.Background),
        Focus = new TgAttribute(colors.Background, colors.Accent),
        HotNormal = new TgAttribute(colors.Accent, colors.Background),
        HotFocus = new TgAttribute(colors.Accent, colors.FocusBackground),
        Highlight = new TgAttribute(colors.Foreground, colors.FocusBackground),
        Disabled = new TgAttribute(colors.Muted, colors.Background)
    };
}

/// <summary>Unicode/ASCII glyphs used by dashboard rows and status lines.</summary>
public static class TuiDashboardFormats
{
    public static string Separator(bool unicode) => unicode ? " · " : " | ";
    public static string StatusDot(bool unicode) => unicode ? "●" : "*";
    public static string TitleSeparator(bool unicode) => unicode ? " — " : " - ";
}

/// <summary>Builds dashboard state rows from real detection output (never synthetic measurements).</summary>
public static class TuiDashboardModel
{
    public static IReadOnlyList<TuiDashboardDisk> BuildRows(
        IEnumerable<CoreDriveInfo> drives, string systemDiskFlag, bool unicode = true)
    {
        var rows = new List<TuiDashboardDisk>();
        foreach (var drive in drives)
        {
            var flags = new List<string>();
            if (drive.IsSystemDisk) flags.Add(systemDiskFlag);
            if (!drive.SupportsSmart) flags.Add("no SMART");
            if (drive.IsRemovable) flags.Add("removable");
            rows.Add(new TuiDashboardDisk(
                string.IsNullOrWhiteSpace(drive.Name) ? drive.Model ?? "?" : drive.Name,
                string.IsNullOrWhiteSpace(drive.Path) ? "?" : drive.Path,
                TuiFormats.Bytes(drive.TotalSize),
                string.IsNullOrWhiteSpace(drive.SerialNumber) ? "N/A" : drive.SerialNumber!,
                string.Join(", ", flags)));
        }
        return rows;
    }

    /// <summary>Formats one detected disk row (same layout as the dashboard list).</summary>
    public static string FormatRow(TuiDashboardDisk row, bool unicode = true)
    {
        ArgumentNullException.ThrowIfNull(row);
        var sep = TuiDashboardFormats.Separator(unicode);
        return $"{row.Name}{sep}{row.Path}{sep}{row.Capacity}{sep}{row.Serial}" +
               (string.IsNullOrEmpty(row.Flags) ? string.Empty : $"{sep}{row.Flags}");
    }

    public static void SynchronizeSelection(TuiContext context, CoreDriveInfo? drive)
    {
        if (drive == null) return;
        if (string.Equals(context.Selection.SelectedDisk?.Path, drive.Path, StringComparison.OrdinalIgnoreCase))
            return;

        context.Selection.SelectedDisk = drive;
        context.Selection.SelectedDiskDisplayName = drive.Name;
    }

    /// <summary>
    /// Resolves the disk row to preselect from the shared selection so returning from a
    /// screen (or refreshing the inventory) keeps the operator's chosen disk.
    /// </summary>
    public static int ResolveSelectedDiskIndex(IReadOnlyList<CoreDriveInfo> drives, string? selectedPath)
    {
        ArgumentNullException.ThrowIfNull(drives);
        if (drives.Count == 0) return -1;
        if (!string.IsNullOrWhiteSpace(selectedPath))
        {
            for (int i = 0; i < drives.Count; i++)
            {
                if (string.Equals(drives[i].Path, selectedPath, StringComparison.OrdinalIgnoreCase))
                    return i;
            }
        }
        return 0;
    }

    public static TuiDashboardState Create(
        TuiContext context, IReadOnlyList<CoreDriveInfo> drives, string status, bool unicode = true)
    {
        var rows = BuildRows(drives, context.L("Tui.Dashboard.SystemDisk"), unicode);
        string NavLabel(string key) => TuiGuiText.ForTerminal(context.L(key))!;
        var navigation = new List<(string Id, string Label)>
        {
            (ScreenIds.DiskSelection, NavLabel("Nav.DiskSelection")),
            (ScreenIds.DiskCards, NavLabel("Nav.DiskCards")),
            (ScreenIds.SmartCheck, NavLabel("Nav.SmartCheck")),
            (ScreenIds.SurfaceTest, NavLabel("Nav.SurfaceTest")),
            (ScreenIds.SeekTest, NavLabel("Nav.SeekTest")),
            (ScreenIds.SafeDestructive, NavLabel("Nav.SafeDestructiveTest")),
            (ScreenIds.AbsoluteDestructive, NavLabel("Nav.DestructiveTest")),
            (ScreenIds.Analysis, NavLabel("Nav.Analysis")),
            (ScreenIds.Comparison, NavLabel("Nav.Comparison")),
            (ScreenIds.History, NavLabel("Nav.History")),
            (ScreenIds.Certificates, NavLabel("Nav.Certificates")),
            (ScreenIds.Report, NavLabel("Nav.Report")),
            (ScreenIds.Backup, NavLabel("Nav.Backup")),
            (ScreenIds.Restore, NavLabel("Nav.Restore")),
            (ScreenIds.Settings, NavLabel("Nav.Settings")),
            (ScreenIds.About, NavLabel("Nav.About"))
        };
        return new TuiDashboardState(drives, rows, navigation, status,
            context.SystemInfo.OsName + TuiDashboardFormats.Separator(unicode) + context.SystemInfo.RuntimeInfo);
    }

    /// <summary>
    /// Formats the live measurement activity panel without inventing missing values.
    /// </summary>
    public static string FormatActivity(TuiMeasurementActivitySnapshot? activity, TuiContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (activity == null)
            return context.L("Tui.Dashboard.Activity.Label", context.L("Tui.Dashboard.Activity.Idle"));

        var na = context.L("Report.Label.NA");
        var progress = activity.ProgressPercent.HasValue
            ? activity.ProgressPercent.Value.ToString("F1", CultureInfo.InvariantCulture)
            : na;
        var speed = activity.ThroughputMbps.HasValue ? TuiFormats.Speed(activity.ThroughputMbps.Value) : na;
        var latency = activity.LatencyMs.HasValue ? TuiFormats.Latency(activity.LatencyMs.Value) : na;
        var eta = activity.Eta.HasValue ? TuiFormats.Duration(activity.Eta.Value) : na;
        var phase = string.IsNullOrWhiteSpace(activity.Phase) ? na : activity.Phase!;
        return context.L("Tui.Dashboard.Activity.Label",
            context.L("Tui.Dashboard.Activity.Running",
                activity.TestType, activity.DiskModel, phase, progress, speed, latency, eta));
    }

    /// <summary>
    /// Formats the selected disk's real detected metadata. Unknown values are shown as N/A;
    /// no temperature, speed or SMART health is invented when unavailable.
    /// </summary>
    /// <summary>Formats the live throughput/latency sparklines from bounded real series.</summary>
    public static string FormatActivityCharts(
        TuiMeasurementActivitySnapshot? activity,
        IReadOnlyList<double?> throughput,
        IReadOnlyList<double?> latency,
        TuiContext context,
        int width,
        bool unicode)
    {
        if (activity == null)
            return context.L("Tui.Dashboard.Activity.ChartIdle");
        int chartWidth = Math.Clamp(width - 14, 8, 80);
        string throughputText = throughput.Count > 0 && throughput.Any(v => v.HasValue)
            ? TuiSparkline.Render(throughput, chartWidth, unicode)
            : "N/A";
        string latencyText = latency.Count > 0 && latency.Any(v => v.HasValue)
            ? TuiSparkline.Render(latency, chartWidth, unicode)
            : "N/A";
        return context.L("Tui.Dashboard.Activity.ChartThroughput", throughputText) + Environment.NewLine +
               context.L("Tui.Dashboard.Activity.ChartLatency", latencyText);
    }

    public static string FormatDetail(CoreDriveInfo? drive, TuiContext context, SmartaData? smart = null,
        bool unicode = true, bool smartLoading = false)
    {
        if (drive == null)
        {
            return context.L("Tui.Dashboard.NoDiskSelected");
        }

        var name = !string.IsNullOrWhiteSpace(drive.Name)
            ? drive.Name
            : !string.IsNullOrWhiteSpace(drive.Model) ? drive.Model : "?";
        var serial = string.IsNullOrWhiteSpace(drive.SerialNumber) ? "N/A" : drive.SerialNumber!;
        var firmware = string.IsNullOrWhiteSpace(drive.FirmwareVersion) ? "N/A" : drive.FirmwareVersion!;
        var capacity = drive.TotalSize > 0 ? TuiFormats.Capacity(drive.TotalSize) : "N/A";
        var flags = new List<string>();
        if (drive.IsSystemDisk) flags.Add(context.L("Tui.Dashboard.SystemDisk"));
        if (drive.IsRemovable) flags.Add(context.L("Tui.Dashboard.Detail.Removable"));
        if (drive.IsSolidState == true) flags.Add(context.L("Tui.Dashboard.Detail.SolidState"));
        var flagsText = flags.Count == 0
            ? context.L("Tui.Dashboard.Detail.NoFlags")
            : string.Join(", ", flags);
        var smartSupported = drive.SupportsSmart
            ? context.L("Tui.Dashboard.Detail.Yes")
            : context.L("Tui.Dashboard.Detail.No");

        var lines = new List<string>
        {
            context.L("Tui.Dashboard.Detail.Name", name),
            context.L("Tui.Dashboard.Detail.Path",
                string.IsNullOrWhiteSpace(drive.Path) ? "?" : drive.Path),
            context.L("Tui.Dashboard.Detail.Capacity", capacity),
            context.L("Tui.Dashboard.Detail.Bus", TuiFormats.BusTypeDisplay(drive)),
            context.L("Tui.Dashboard.Detail.Serial", serial),
            context.L("Tui.Dashboard.Detail.Firmware", firmware),
            context.L("Tui.Dashboard.Detail.Smart", smartSupported) + TuiDashboardFormats.Separator(unicode) +
                context.L("Tui.Dashboard.Detail.Volumes", drive.Volumes?.Count ?? 0),
            context.L("Tui.Dashboard.Detail.Flags", flagsText)
        };

        if (smart != null)
        {
            var health = DiskChecker.Core.Scoring.SafeDestructiveScoring.EvaluateHealth(smart) switch
            {
                DiskChecker.Core.Scoring.SafeDestructiveHealth.Warning =>
                    context.L("Tui.Dashboard.Health.Warning"),
                DiskChecker.Core.Scoring.SafeDestructiveHealth.Critical =>
                    context.L("Tui.Dashboard.Health.Critical"),
                _ => context.L("Tui.Dashboard.Health.Healthy")
            };
            var powerOn = smart.PowerOnHours.HasValue
                ? smart.PowerOnHours.Value.ToString(CultureInfo.InvariantCulture)
                : "N/A";
            var smartSummary = string.Join(TuiDashboardFormats.Separator(unicode),
                context.L("Tui.Dashboard.Detail.Temperature", TuiFormats.Temperature(smart.Temperature)),
                context.L("Tui.Dashboard.Detail.Health", health),
                context.L("Tui.Dashboard.Detail.PowerOn", powerOn));
            lines.Add(smartSummary);
        }
        else if (drive.SupportsSmart)
        {
            lines.Add(context.L(smartLoading
                ? "Tui.Smart.Overview.Loading"
                : "Tui.Dashboard.Detail.SmartDataUnavailable"));
        }

        return string.Join(Environment.NewLine, lines);
    }
}

/// <summary>
/// Terminal.Gui 2.x entry dashboard: real disk inventory, full keyboard/mouse navigation,
/// responsive layout, semantic themes and a clean handoff to the existing screen stack.
/// </summary>
public static class TuiGuiDashboard
{
    public static async Task<string?> RunAsync(TuiContext context, CancellationToken cancellationToken)
    {
        IReadOnlyList<CoreDriveInfo> drives;
        string status;
        try
        {
            drives = await context.DiskCache.GetDrivesAsync(false).WaitAsync(cancellationToken).ConfigureAwait(false);
            status = drives.Count == 0 ? context.L("Tui.Dashboard.Empty") : context.L("Tui.Dashboard.Loaded", drives.Count);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            drives = Array.Empty<CoreDriveInfo>();
            status = context.L("Tui.Dashboard.DetectFailed", ex.Message);
        }

        using IApplication app = Terminal.Gui.App.Application.Create();
        app.Init();
        Window? window = null;
        string? chosenScreen = null;
        try
        {
            var state = TuiDashboardModel.Create(context, drives, status, TuiThemeManager.SupportsUnicode);
            window = BuildWindow(context, state, app,
                target => { chosenScreen = target; if (window != null) app.RequestStop(window); },
                () => { if (window != null) app.RequestStop(window); });
            app.Run(window);
            return chosenScreen;
        }
        finally
        {
            window?.Dispose();
        }
    }

    internal static Window BuildWindow(
        TuiContext context,
        TuiDashboardState state,
        IApplication app,
        Action<string> chooseScreen,
        Action exit)
    {
        var palette = TuiGuiTheme.FromTheme(TuiThemeManager.Current, TuiThemeManager.ColorMode);
        var scheme = TuiGuiTheme.ToTerminalScheme(palette);
        var window = new Window
        {
            Title = $"DiskChecker {context.SystemInfo.AppVersion}{TuiDashboardFormats.TitleSeparator(TuiThemeManager.SupportsUnicode)}{context.L("Tui.Dashboard.Title")}",
            X = 0, Y = 0, Width = Dim.Fill(), Height = Dim.Fill()
        };
        window.SetScheme(scheme);

        var header = new Label
        {
            Text = context.L("Tui.Dashboard.Header", context.SystemInfo.OsName,
                context.SystemInfo.RuntimeInfo, TuiThemeManager.Current.ToString()),
            X = 1, Y = 0, Width = Dim.Fill(1), Height = 1
        };
        window.Add(header);

        var wide = TuiDashboardLayout.IsWide(Math.Max(TuiDashboardLayout.MinimumWidth, context.Io.Width));
        var navWidth = wide ? Dim.Absolute(TuiDashboardLayout.ComputeColumns(context.Io.Width).NavigationColumns) : Dim.Fill();
        var allNavigation = state.Navigation
            .Select(item => new TuiCommandPaletteEntry(item.Id, item.Label))
            .ToArray();
        IReadOnlyList<TuiCommandPaletteEntry> currentNavigation = allNavigation;
        var searchLabel = new Label
        {
            Text = context.L("Common.Search") + ":",
            X = 0, Y = 1, Width = 8, Height = 1
        };
        int navigationColumns = wide
            ? TuiDashboardLayout.ComputeColumns(context.Io.Width).NavigationColumns
            : Math.Max(TuiDashboardLayout.MinimumWidth, context.Io.Width);
        var searchField = new TextField
        {
            X = Pos.Right(searchLabel) + 1,
            Y = 1,
            Width = Dim.Absolute(Math.Max(5, navigationColumns - 10)),
            Height = 1,
            CanFocus = true
        };
        var navigation = new ListView
        {
            Title = context.L("Tui.Dashboard.Navigation"),
            X = 0, Y = 2,
            Width = navWidth,
            Height = wide ? Dim.Fill(8) : Dim.Absolute(6),
            CanFocus = true
        };
        navigation.SetSource(new ObservableCollection<string>(allNavigation.Select(item => item.Label)));
        navigation.SelectedItem = 0;
        window.Add(searchLabel);
        window.Add(searchField);
        window.Add(navigation);

        var contentX = wide ? Pos.Right(navigation) : 0;
        var contentY = wide ? Pos.Absolute(1) : Pos.Bottom(navigation);
        var content = new FrameView
        {
            Title = context.L("Tui.Dashboard.Disks"),
            X = contentX, Y = contentY,
            Width = Dim.Fill(),
            Height = wide ? Dim.Fill(7) : Dim.Fill(14),
            CanFocus = true
        };
        window.Add(content);

        // Single-line frame with a focusable parent so the disk list can be reached
        // by keyboard (F6/Tab) as well as by mouse.
        var contentBody = TuiGuiLayout.CreateBody(content);

        var diskList = new ListView
        {
            X = 0, Y = 0,
            Width = Dim.Fill(),
            Height = Dim.Percent(40),
            CanFocus = true
        };
        var currentDrives = state.Drives;
        string? initialSelectionPath = context.Selection.SelectedDisk?.Path;
        bool initializingDiskList = false;
        var detail = new Label
        {
            X = 0, Y = Pos.Bottom(diskList), Width = Dim.Fill(), Height = Dim.Percent(43),
            Text = TuiDashboardModel.FormatDetail(
                state.Drives.Count == 0 ? null : state.Drives[0], context,
                unicode: TuiThemeManager.SupportsUnicode)
        };
        var activityLabel = new Label
        {
            X = 0, Y = Pos.Bottom(detail), Width = Dim.Fill(), Height = 1,
            Text = TuiDashboardModel.FormatActivity(TuiMeasurementActivityTracker.Current, context)
        };
        var (initialThroughput, initialLatency) = TuiMeasurementActivityTracker.GetSeriesSnapshots();
        var chartLabel = new Label
        {
            X = 0, Y = Pos.Bottom(activityLabel), Width = Dim.Fill(), Height = 2,
            Text = TuiDashboardModel.FormatActivityCharts(TuiMeasurementActivityTracker.Current,
                initialThroughput, initialLatency, context, Math.Max(20, context.Io.Width - 2), TuiThemeManager.SupportsUnicode)
        };
        var smartGeneration = 0;
        CancellationTokenSource? smartCts = null;
        void UpdateDetail()
        {
            if (diskList.SelectedItem is null && currentDrives.Count > 0)
            {
                int preferred = TuiDashboardModel.ResolveSelectedDiskIndex(
                    currentDrives, context.Selection.SelectedDisk?.Path ?? initialSelectionPath);
                initializingDiskList = true;
                try
                {
                    diskList.SelectedItem = preferred >= 0 ? preferred : 0;
                }
                finally
                {
                    initializingDiskList = false;
                }
            }
            var index = diskList.SelectedItem;
            var drive = index is >= 0 && index < currentDrives.Count
                ? currentDrives[index.Value]
                : null;
            var generation = ++smartGeneration;
            smartCts?.Cancel();
            smartCts = null;
            TuiDashboardModel.SynchronizeSelection(context, drive);
            detail.Text = TuiDashboardModel.FormatDetail(drive, context, unicode: TuiThemeManager.SupportsUnicode);
            app.LayoutAndDraw();

            if (drive == null || !drive.SupportsSmart ||
                context.GetService<ISmartaProvider>() is not { } smartProvider)
            {
                return;
            }

            var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            smartCts = cts;
            _ = Task.Run(async () =>
            {
                try
                {
                    var smart = await smartProvider.GetSmartaDataAsync(drive.Path, cts.Token)
                        .ConfigureAwait(false);
                    app.Invoke(() =>
                    {
                        if (generation != smartGeneration) return;
                        detail.Text = TuiDashboardModel.FormatDetail(drive, context, smart, TuiThemeManager.SupportsUnicode);
                        app.LayoutAndDraw();
                    });
                }
                catch (OperationCanceledException)
                {
                    // Selection changed or SMART query timed out; keep real metadata without fake values.
                }
                catch (Exception)
                {
                    // SMART unavailable; the detail already shows the unavailable state.
                }
            });
        }
        void SetDiskRows(IReadOnlyList<TuiDashboardDisk> rows, string? preferredPath)
        {
            var items = rows.Count == 0
                ? new ObservableCollection<string> { context.L("Tui.Dashboard.Empty") }
                : new ObservableCollection<string>(rows.Select(row =>
                    TuiDashboardModel.FormatRow(row, TuiThemeManager.SupportsUnicode)));
            initializingDiskList = true;
            try
            {
                diskList.SetSource(items);
                int index = rows.Count == 0
                    ? -1
                    : TuiDashboardModel.ResolveSelectedDiskIndex(currentDrives, preferredPath);
                diskList.SelectedItem = index >= 0 ? index : null;
            }
            finally
            {
                initializingDiskList = false;
            }
        }
        SetDiskRows(state.Rows, initialSelectionPath);
        diskList.ValueChanged += (_, _) =>
        {
            if (!initializingDiskList)
                UpdateDetail();
        };
        UpdateDetail();
        contentBody.Add(diskList);
        contentBody.Add(detail);
        contentBody.Add(activityLabel);
        contentBody.Add(chartLabel);
        // Re-apply the shared selection after the first layout pass; ListView may
        // normalise its SelectedItem while being attached to the window.
        window.Initialized += (_, _) =>
        {
            if (currentDrives.Count == 0)
                return;
            int preferred = TuiDashboardModel.ResolveSelectedDiskIndex(
                currentDrives, context.Selection.SelectedDisk?.Path ?? initialSelectionPath);
            if (preferred >= 0 && diskList.SelectedItem != preferred)
            {
                initializingDiskList = true;
                try
                {
                    diskList.SelectedItem = preferred;
                }
                finally
                {
                    initializingDiskList = false;
                }
            }
            UpdateDetail();
            app.LayoutAndDraw();
        };
        app.AddTimeout(TimeSpan.FromSeconds(1), () =>
        {
            activityLabel.Text = TuiDashboardModel.FormatActivity(TuiMeasurementActivityTracker.Current, context);
            var (throughput, latency) = TuiMeasurementActivityTracker.GetSeriesSnapshots();
            int width = contentBody.Viewport.Width > 0 ? contentBody.Viewport.Width : Math.Max(20, context.Io.Width - 2);
            chartLabel.Text = TuiDashboardModel.FormatActivityCharts(TuiMeasurementActivityTracker.Current,
                throughput, latency, context, width, TuiThemeManager.SupportsUnicode);
            return true;
        });

        var actions = new FrameView
        {
            Title = context.L("Tui.Dashboard.Actions"),
            X = 0, Y = Pos.AnchorEnd(6), Width = Dim.Fill(), Height = 6
        };
        window.Add(actions);
        var actionsBody = TuiGuiLayout.CreateBody(actions);
        var hintLabel = new Label
        {
            X = 1, Y = 1, Width = Dim.Fill(2), Height = 1,
            Text = context.L("Tui.Dashboard.Hint")
        };
        var keysHintLabel = new Label
        {
            X = 1, Y = 2, Width = Dim.Fill(2), Height = 1,
            Text = context.L("Tui.Dashboard.HintKeys")
        };
        actionsBody.Add(hintLabel, keysHintLabel);

        void OpenSelected()
        {
            var index = navigation.SelectedItem ?? 0;
            if (currentNavigation.Count > 0 && index >= 0 && index < currentNavigation.Count)
                chooseScreen(currentNavigation[index].Id);
        }

        void UpdateNavigation()
        {
            currentNavigation = TuiCommandPalette.Filter(allNavigation, searchField.Text);
            navigation.SetSource(new ObservableCollection<string>(currentNavigation.Count == 0
                ? new[] { context.L("Tui.Dashboard.NoMatch") }
                : currentNavigation.Select(item => item.Label)));
            navigation.SelectedItem = currentNavigation.Count == 0 ? null : 0;
            app.LayoutAndDraw();
        }

        searchField.ValueChanged += (_, _) => UpdateNavigation();
        searchField.Accepted += (_, _) => OpenSelected();
        navigation.Accepted += (_, _) => OpenSelected();

        var openButton = new Button
        {
            Text = context.L("Tui.Dashboard.Open"),
            X = 1, Y = 0
        };
        openButton.Accepted += (_, _) => OpenSelected();
        var refreshButton = new Button
        {
            Text = context.L("Tui.Dashboard.Refresh"),
            X = Pos.Right(openButton) + 1, Y = 0
        };
        var themeButton = new Button
        {
            Text = context.L("Tui.Dashboard.Theme"),
            X = Pos.Right(refreshButton) + 1, Y = 0
        };
        void CycleTheme()
        {
            var next = TuiThemeManager.Current switch
            {
                TuiThemeVariant.Dark => TuiThemeVariant.Light,
                TuiThemeVariant.Light => TuiThemeVariant.HighContrast,
                _ => TuiThemeVariant.Dark
            };
            TuiThemeManager.SetVariant(next);
            var setting = next switch
            {
                TuiThemeVariant.Light => "light",
                TuiThemeVariant.HighContrast => "contrast",
                _ => "dark"
            };
            if (context.GetService<ISettingsService>() is { } themeSettings)
                _ = themeSettings.SetTuiThemeAsync(setting);
            TuiGuiLayout.ApplyTheme(window, app);
            header.Text = context.L("Tui.Dashboard.Header", context.SystemInfo.OsName,
                context.SystemInfo.RuntimeInfo, next.ToString());
            app.LayoutAndDraw(true);
        }
        themeButton.Accepted += (_, _) => CycleTheme();
        var exitButton = new Button
        {
            Text = context.L("Tui.Dashboard.Exit"),
            X = Pos.Right(themeButton) + 1, Y = 0
        };
        exitButton.Accepted += (_, _) => exit();
        TuiGuiLayout.AddActionButtons(actionsBody, openButton, refreshButton, themeButton, exitButton);

        var statusDot = TuiDashboardFormats.StatusDot(TuiThemeManager.SupportsUnicode);
        var statusSep = TuiThemeManager.SupportsUnicode ? "   ·   " : "   |   ";
        var statusLabel = new Label
        {
            Text = statusDot + " " + state.Status + statusSep + state.StatusDetail,
            X = 1, Y = 3, Width = Dim.Fill(2), Height = 1
        };
        actionsBody.Add(statusLabel);
        refreshButton.Accepted += (_, _) => RefreshAsync();
        window.KeyDown += (_, key) =>
        {
            switch (TuiDashboardShortcuts.Map(key.KeyCode))
            {
                case TuiDashboardShortcut.Refresh:
                    key.Handled = true;
                    RefreshAsync();
                    break;
                case TuiDashboardShortcut.Exit:
                    key.Handled = true;
                    exit();
                    break;
                case TuiDashboardShortcut.CommandPalette:
                    key.Handled = true;
                    searchField.SetFocus();
                    app.LayoutAndDraw();
                    break;
                case TuiDashboardShortcut.FocusDisks:
                    key.Handled = true;
                    diskList.SetFocus();
                    app.LayoutAndDraw();
                    break;
                case TuiDashboardShortcut.ToggleTheme:
                    key.Handled = true;
                    CycleTheme();
                    break;
            }
        };

        void RefreshAsync()
        {
            statusLabel.Text = context.L("Tui.Dashboard.Refreshing");
            app.LayoutAndDraw();
            _ = Task.Run(async () =>
            {
                try
                {
                    context.DiskCache.ClearCache();
                    var refreshed = await context.DiskCache.GetDrivesAsync(true).ConfigureAwait(false);
                    app.Invoke(() =>
                    {
                        var preferredPath = context.Selection.SelectedDisk?.Path
                            ?? (diskList.SelectedItem is int idx && idx >= 0 && idx < currentDrives.Count
                                ? currentDrives[idx].Path
                                : null);
                        var next = TuiDashboardModel.Create(context, refreshed,
                            refreshed.Count == 0 ? context.L("Tui.Dashboard.Empty")
                                : context.L("Tui.Dashboard.Loaded", refreshed.Count),
                            TuiThemeManager.SupportsUnicode);
                        currentDrives = next.Drives;
                        SetDiskRows(next.Rows, preferredPath);
                        UpdateDetail();
                        statusLabel.Text = statusDot + " " + next.Status + statusSep + next.StatusDetail;
                        app.LayoutAndDraw();
                    });
                }
                catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException)
                {
                    app.Invoke(() =>
                    {
                        statusLabel.Text = statusDot + " " + context.L("Tui.Dashboard.DetectFailed", ex.Message);
                        app.LayoutAndDraw();
                    });
                }
            });
        }

        return window;
    }
}
