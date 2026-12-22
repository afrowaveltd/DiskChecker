using System.Collections.ObjectModel;
using System.Globalization;
using DiskChecker.Core.Interfaces;
using DiskChecker.Core.Models;
using DiskChecker.TUI.Screens;
using DiskChecker.TUI.Services;
using Terminal.Gui.App;
using Terminal.Gui.Drivers;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace DiskChecker.TUI.App;

/// <summary>Pure formatting for the native read-only disk selection overview.</summary>
public static class TuiDiskSelectionModel
{
    /// <summary>Formats one detected disk using the same real fields as the dashboard list.</summary>
    public static string FormatRow(CoreDriveInfo disk, TuiContext context, bool unicode = true)
    {
        ArgumentNullException.ThrowIfNull(disk);
        ArgumentNullException.ThrowIfNull(context);
        var row = TuiDashboardModel.BuildRows(
            new[] { disk }, context.L("Tui.Dashboard.SystemDisk"), unicode)[0];
        return TuiDashboardModel.FormatRow(row, unicode);
    }

    /// <summary>
    /// Formats the selected disk's detected metadata plus SMART health/grade when real
    /// SMART data were loaded. Missing values stay N/A; loading is an explicit state.
    /// </summary>
    public static string FormatDetail(
        CoreDriveInfo? disk,
        SmartaData? smart,
        QualityRating? quality,
        TuiContext context,
        bool unicode = true,
        bool smartLoading = false)
    {
        ArgumentNullException.ThrowIfNull(context);
        var detail = TuiDashboardModel.FormatDetail(disk, context, smart, unicode, smartLoading);
        if (disk == null || smart == null || quality == null)
            return detail;

        var sep = TuiDashboardFormats.Separator(unicode);
        var grade = context.L("DiskCardDetailView.Grade") + ": " + quality.Grade;
        var score = context.L("DiskCardDetailView.Score") + ": " +
                    quality.Score.ToString("F0", CultureInfo.InvariantCulture) + "/100";
        return detail + Environment.NewLine + grade + sep + score;
    }

    /// <summary>Header line for the detected disk count or the explicit empty state.</summary>
    public static string Header(int driveCount, TuiContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return driveCount == 0
            ? context.L("Tui.DiskSelection.HealthSummary.NoDisks")
            : context.L("Tui.DiskSelection.Loaded", driveCount.ToString(CultureInfo.InvariantCulture));
    }
}

/// <summary>
/// Native read-only disk inventory and selection overview. Disk detection and the
/// selected disk's SMART detail load off the UI loop with generation guards; selecting
/// a row updates the shared selection used by every other native screen. Lock/history
/// and other per-disk actions stay in the classic DiskSelection screen via handoff.
/// </summary>
public static class TuiGuiDiskSelection
{
    public static async Task<string?> RunAsync(TuiContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        cancellationToken.ThrowIfCancellationRequested();

        IReadOnlyList<CoreDriveInfo> initialDrives;
        string headerText;
        try
        {
            initialDrives = await context.DiskCache.GetDrivesAsync(false)
                .WaitAsync(cancellationToken).ConfigureAwait(false);
            headerText = TuiDiskSelectionModel.Header(initialDrives.Count, context);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            initialDrives = Array.Empty<CoreDriveInfo>();
            headerText = context.L("Tui.DiskSelection.Native.LoadFailed", ex.Message);
        }

        using IApplication app = Terminal.Gui.App.Application.Create();
        app.Init();

        var colors = TuiGuiTheme.FromTheme(TuiThemeManager.Current, TuiThemeManager.ColorMode);
        using var window = new Window
        {
            Title = context.L("Nav.DiskSelection"),
            X = 0, Y = 0, Width = Dim.Fill(), Height = Dim.Fill()
        };
        window.SetScheme(TuiGuiTheme.ToTerminalScheme(colors));

        var header = new Label
        {
            X = 1, Y = 0, Width = Dim.Fill(1), Height = 1,
            Text = headerText
        };
        var listFrame = new FrameView
        {
            Title = context.L("Disk.PhysicalDisks"),
            X = 0, Y = 1, Width = Dim.Fill(), Height = Dim.Percent(40)
        };
        var listBody = TuiGuiLayout.CreateBody(listFrame);
        var list = new ListView
        {
            X = 0, Y = 0, Width = Dim.Fill(), Height = Dim.Fill(),
            CanFocus = true
        };
        listBody.Add(list);
        var detail = new Label
        {
            X = 1, Y = Pos.Bottom(listFrame), Width = Dim.Fill(2), Height = Dim.Fill(6)
        };
        window.Add(header, listFrame, detail);

        var actions = new FrameView
        {
            X = 0, Y = Pos.AnchorEnd(5), Width = Dim.Fill(), Height = 5
        };
        var actionsBody = TuiGuiLayout.CreateBody(actions);
        var openButton = new Button
        {
            X = 1, Y = 0, Text = context.L("Tui.DiskSelection.Open")
        };
        var refreshButton = new Button
        {
            X = Pos.Right(openButton) + 1, Y = 0, Text = context.L("Common.Refresh")
        };
        var classicButton = new Button
        {
            X = 1, Y = 1, Text = context.L("Tui.DiskSelection.Native.Classic")
        };
        var backButton = new Button
        {
            X = Pos.Right(classicButton) + 1, Y = 1, Text = context.L("Common.Back")
        };
        TuiGuiLayout.AddActionButtons(actionsBody, openButton, refreshButton, classicButton, backButton);
        var hint = new Label
        {
            X = 1, Y = 2, Width = Dim.Fill(2), Height = 1,
            Text = context.L("Tui.DiskSelection.Native.Hint")
        };
        actionsBody.Add(hint);
        window.Add(actions);

        string? nextScreen = null;
        bool disposed = false;
        bool refreshing = false;
        int loadGeneration = 0;
        int smartGeneration = 0;
        CancellationTokenSource? smartCts = null;
        IReadOnlyList<CoreDriveInfo> currentDrives = initialDrives;
        string? initialSelectionPath = context.Selection.SelectedDisk?.Path;
        bool initializingList = false;

        void Close()
        {
            disposed = true;
            smartCts?.Cancel();
            smartCts = null;
            nextScreen = null;
            app.RequestStop(window);
        }

        CoreDriveInfo? SelectedDrive()
        {
            var index = list.SelectedItem ?? -1;
            return index >= 0 && index < currentDrives.Count ? currentDrives[index] : null;
        }

        void SetRows(string? preferredPath)
        {
            initializingList = true;
            try
            {
                if (currentDrives.Count == 0)
                {
                    list.SetSource(new ObservableCollection<string>
                    {
                        context.L("Tui.DiskSelection.HealthSummary.NoDisks")
                    });
                    list.SelectedItem = null;
                    return;
                }

                list.SetSource(new ObservableCollection<string>(currentDrives.Select(drive =>
                    TuiDiskSelectionModel.FormatRow(drive, context, TuiThemeManager.SupportsUnicode))));
                int index = TuiDashboardModel.ResolveSelectedDiskIndex(currentDrives, preferredPath);
                list.SelectedItem = index >= 0 ? index : 0;
            }
            finally
            {
                initializingList = false;
            }
        }

        void LoadSmartFor(CoreDriveInfo drive, int generation)
        {
            smartCts?.Cancel();
            smartCts = null;
            if (!drive.SupportsSmart || context.GetService<ISmartaProvider>() is not { } provider)
                return;

            var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            smartCts = cts;
            _ = Task.Run(async () =>
            {
                try
                {
                    var smart = await provider.GetSmartaDataAsync(drive.Path, cts.Token)
                        .ConfigureAwait(false);
                    var quality = context.GetService<IQualityCalculator>()?.CalculateQuality(smart);
                    app.Invoke(() =>
                    {
                        if (disposed || generation != smartGeneration) return;
                        detail.Text = TuiDiskSelectionModel.FormatDetail(
                            drive, smart, quality, context, TuiThemeManager.SupportsUnicode);
                        app.LayoutAndDraw();
                    });
                }
                catch (OperationCanceledException)
                {
                    // Selection changed, timeout or screen closed; keep the honest loading/unavailable state.
                }
                catch (Exception)
                {
                    // SMART unavailable; detected metadata already shows the unavailable state.
                }
            }, CancellationToken.None);
        }

        void UpdateButtons()
        {
            openButton.Enabled = !disposed && SelectedDrive() != null;
            refreshButton.Enabled = !disposed && !refreshing;
            classicButton.Enabled = !disposed;
            backButton.Enabled = !disposed;
        }

        void UpdateDetail()
        {
            if (list.SelectedItem is null && currentDrives.Count > 0)
            {
                int preferred = TuiDashboardModel.ResolveSelectedDiskIndex(currentDrives,
                    context.Selection.SelectedDisk?.Path ?? initialSelectionPath);
                initializingList = true;
                try
                {
                    list.SelectedItem = preferred >= 0 ? preferred : 0;
                }
                finally
                {
                    initializingList = false;
                }
            }

            var drive = SelectedDrive();
            var generation = ++smartGeneration;
            smartCts?.Cancel();
            smartCts = null;
            TuiDashboardModel.SynchronizeSelection(context, drive);
            detail.Text = TuiDiskSelectionModel.FormatDetail(
                drive, null, null, context, TuiThemeManager.SupportsUnicode,
                smartLoading: drive?.SupportsSmart == true);
            UpdateButtons();
            app.LayoutAndDraw();
            if (drive != null)
                LoadSmartFor(drive, generation);
        }

        void LoadDrives(bool forceRefresh)
        {
            if (refreshing) return;
            refreshing = true;
            var generation = ++loadGeneration;
            header.Text = context.L("Tui.DiskSelection.Native.Loading");
            UpdateButtons();
            app.LayoutAndDraw();
            var preferredPath = SelectedDrive()?.Path ??
                                context.Selection.SelectedDisk?.Path ??
                                initialSelectionPath;
            _ = Task.Run(async () =>
            {
                try
                {
                    if (forceRefresh)
                        context.DiskCache.ClearCache();
                    var refreshed = await context.DiskCache.GetDrivesAsync(forceRefresh)
                        .ConfigureAwait(false);
                    app.Invoke(() =>
                    {
                        if (disposed || generation != loadGeneration) return;
                        refreshing = false;
                        currentDrives = refreshed;
                        initialSelectionPath = preferredPath;
                        header.Text = TuiDiskSelectionModel.Header(refreshed.Count, context);
                        SetRows(preferredPath);
                        UpdateDetail();
                        app.LayoutAndDraw();
                    });
                }
                catch (OperationCanceledException)
                {
                    // Closing the screen cancels detection.
                }
                catch (Exception ex)
                {
                    app.Invoke(() =>
                    {
                        if (disposed || generation != loadGeneration) return;
                        refreshing = false;
                        header.Text = context.L("Tui.DiskSelection.Native.LoadFailed", ex.Message);
                        UpdateButtons();
                        app.LayoutAndDraw();
                    });
                }
            }, CancellationToken.None);
        }

        list.ValueChanged += (_, _) =>
        {
            if (!initializingList)
                UpdateDetail();
        };
        openButton.Accepted += (_, _) =>
        {
            if (SelectedDrive() == null) return;
            nextScreen = ScreenIds.SmartCheck;
            smartCts?.Cancel();
            app.RequestStop(window);
        };
        refreshButton.Accepted += (_, _) => LoadDrives(forceRefresh: true);
        classicButton.Accepted += (_, _) =>
        {
            nextScreen = ScreenIds.DiskSelection;
            smartCts?.Cancel();
            app.RequestStop(window);
        };
        backButton.Accepted += (_, _) => Close();
        window.KeyDown += (_, key) =>
        {
            if (TuiDashboardShortcuts.Map(key.KeyCode) == TuiDashboardShortcut.Exit)
            {
                key.Handled = true;
                Close();
            }
        };
        window.Initialized += (_, _) =>
        {
            if (currentDrives.Count > 0)
            {
                int preferred = TuiDashboardModel.ResolveSelectedDiskIndex(currentDrives,
                    context.Selection.SelectedDisk?.Path ?? initialSelectionPath);
                if (preferred >= 0 && list.SelectedItem != preferred)
                {
                    initializingList = true;
                    try
                    {
                        list.SelectedItem = preferred;
                    }
                    finally
                    {
                        initializingList = false;
                    }
                }
            }
            UpdateDetail();
            app.LayoutAndDraw();
        };

        SetRows(initialSelectionPath);
        UpdateDetail();
        // Terminal.Gui 2.2.2 Run(IRunnable) has no CancellationToken overload; shutdown is
        // driven by the close/Esc handlers and the caller's cancellation check.
#pragma warning disable CA2016
        app.Run(window);
#pragma warning restore CA2016
        disposed = true;
        smartCts?.Cancel();
        await Task.CompletedTask;
        return nextScreen;
    }
}
