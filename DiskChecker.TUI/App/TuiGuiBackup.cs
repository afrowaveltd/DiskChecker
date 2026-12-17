using System.Collections.ObjectModel;
using DiskChecker.Core.Models;
using DiskChecker.TUI.Screens;
using DiskChecker.TUI.Services;
using Terminal.Gui.App;
using Terminal.Gui.Drivers;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace DiskChecker.TUI.App;

/// <summary>Pure formatting and safe mode navigation for the native backup overview.</summary>
public static class TuiBackupModel
{
    public static TuiBackupMode NextMode(TuiBackupMode mode) =>
        mode == TuiBackupMode.VhdxImage ? TuiBackupMode.RawImage : TuiBackupMode.VhdxImage;

    public static string ModeLabel(TuiBackupMode mode, TuiContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return mode == TuiBackupMode.VhdxImage
            ? context.L("Backup.Mode.Vhdx")
            : context.L("Backup.Mode.Raw");
    }

    public static string FormatTargetRow(TuiBackupTarget target, bool unicode = true)
    {
        ArgumentNullException.ThrowIfNull(target);
        var sep = TuiDashboardFormats.Separator(unicode);
        return string.Join(sep,
            TuiFormats.Ellipsis(target.Label, 20),
            TuiFormats.Ellipsis(target.Root, 30),
            TuiFormats.DecimalSize(target.FreeBytes),
            TuiFormats.DecimalSize(target.TotalBytes));
    }

    public static IReadOnlyList<string> FormatSummary(
        CoreDriveInfo disk,
        TuiBackupMode mode,
        TuiBackupTarget? target,
        TuiContext context)
    {
        ArgumentNullException.ThrowIfNull(disk);
        ArgumentNullException.ThrowIfNull(context);
        var na = context.L("Common.NotAvailable");
        long required = TuiImageBackupService.GetRequiredBytes(disk.TotalSize, mode);
        long reserve = TuiImageBackupService.SystemReserveBytes;
        var lines = new List<string>
        {
            context.L("Tui.Backup.Label.Model") + ": " + (string.IsNullOrWhiteSpace(disk.Name) ? na : disk.Name),
            context.L("Tui.Backup.Label.Path") + ": " + (string.IsNullOrWhiteSpace(disk.Path) ? na : disk.Path),
            context.L("Tui.Backup.Label.Size") + ": " + TuiFormats.DecimalSize(disk.TotalSize),
            context.L("Tui.Backup.Native.Mode", ModeLabel(mode, context)),
            context.L("Tui.Backup.Native.Target", target?.Root ?? na),
            context.L("Tui.Backup.Native.Needed", TuiFormats.DecimalSize(required)),
            context.L("Tui.Backup.Native.Free",
                target == null ? na : TuiFormats.DecimalSize(target.FreeBytes)),
            context.L("Tui.Backup.Native.Reserve", TuiFormats.DecimalSize(reserve))
        };

        if (target == null)
        {
            lines.Add(context.L("Tui.Backup.Native.NoTarget"));
        }
        else
        {
            bool fits = target.Fits(required, reserve);
            var yes = context.L("Tui.Certificates.Detail.Yes");
            var no = context.L("Tui.Certificates.Detail.No");
            lines.Add(context.L("Tui.Backup.Native.Fits", fits ? yes : no));
            lines.Add(fits
                ? context.L("Tui.Backup.Native.Ready")
                : context.L("Tui.Backup.Native.LowSpace"));
        }

        return lines;
    }
}

/// <summary>
/// Native read-only backup readiness overview: source metadata, raw/VHDx mode, writable
/// target volumes, required/free space and reserve. Nothing is written here; actual backup
/// (including file-level folder selection and progress) stays in classic Backup via handoff.
/// </summary>
public static class TuiGuiBackup
{
    public static async Task<string?> RunAsync(TuiContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        cancellationToken.ThrowIfCancellationRequested();

        using IApplication app = Terminal.Gui.App.Application.Create();
        app.Init();

        var colors = TuiGuiTheme.FromTheme(TuiThemeManager.Current, TuiThemeManager.ColorMode);
        using var window = new Window
        {
            Title = context.L("Nav.Backup"),
            X = 0, Y = 0, Width = Dim.Fill(), Height = Dim.Fill()
        };
        window.SetScheme(TuiGuiTheme.ToTerminalScheme(colors));

        var list = new ListView
        {
            X = 0, Y = 0, Width = Dim.Fill(), Height = Dim.Percent(32),
            CanFocus = true
        };
        var detail = new Label
        {
            X = 1, Y = Pos.Bottom(list), Width = Dim.Fill(2), Height = Dim.Fill(7)
        };
        window.Add(list, detail);

        var actions = new FrameView
        {
            X = 0, Y = Pos.AnchorEnd(6), Width = Dim.Fill(), Height = 6
        };
        var actionsBody = TuiGuiLayout.CreateBody(actions);
        var modeButton = new Button
        {
            X = 1, Y = 0, Text = context.L("Tui.Backup.Native.CycleMode")
        };
        var refreshButton = new Button
        {
            X = Pos.Right(modeButton) + 1, Y = 0, Text = context.L("Common.Refresh")
        };
        var classicButton = new Button
        {
            X = 1, Y = 2, Text = context.L("Tui.Backup.Native.Classic")
        };
        var backButton = new Button
        {
            X = Pos.Right(classicButton) + 1, Y = 2, Text = context.L("Tui.Backup.Native.Back"),
            IsDefault = true
        };
        actionsBody.Add(modeButton, refreshButton, classicButton, backButton);
        window.Add(actions);

        var disk = context.Selection.SelectedDisk;
        string? nextScreen = null;
        bool disposed = false;
        int loadGeneration = 0;
        TuiBackupMode mode = TuiBackupMode.RawImage;
        IReadOnlyList<TuiBackupTarget> targets = Array.Empty<TuiBackupTarget>();
        TuiBackupTarget? selectedTarget = null;
        string? statusText = null;

        void Close()
        {
            disposed = true;
            nextScreen = null;
            app.RequestStop(window);
        }

        void UpdateDetail()
        {
            if (disk == null)
            {
                detail.Text = context.L("Tui.Backup.NoDisk");
                modeButton.Enabled = false;
                refreshButton.Enabled = false;
                app.LayoutAndDraw();
                return;
            }
            var lines = TuiBackupModel.FormatSummary(disk, mode, selectedTarget, context);
            if (!string.IsNullOrWhiteSpace(statusText))
                lines = lines.Append(string.Empty).Append(statusText).ToArray();
            detail.Text = string.Join(Environment.NewLine, lines);
            modeButton.Enabled = true;
            refreshButton.Enabled = true;
            app.LayoutAndDraw();
        }

        void LoadTargets()
        {
            if (disk == null)
            {
                targets = Array.Empty<TuiBackupTarget>();
                list.SetSource(new ObservableCollection<string>());
                list.SelectedItem = null;
                selectedTarget = null;
                UpdateDetail();
                return;
            }

            var generation = ++loadGeneration;
            statusText = context.L("Tui.Backup.Native.Loading");
            UpdateDetail();
            _ = Task.Run(async () =>
            {
                try
                {
                    var found = await Task.Run(() => TuiImageBackupService.GetWritableTargets(disk.Path),
                        cancellationToken).ConfigureAwait(false);
                    app.Invoke(() =>
                    {
                        if (disposed || generation != loadGeneration) return;
                        targets = found;
                        selectedTarget = found.Count > 0 ? found[0] : null;
                        if (found.Count == 0)
                        {
                            list.SetSource(new ObservableCollection<string>
                            {
                                context.L("Tui.Backup.Native.NoTargets")
                            });
                            list.SelectedItem = null;
                        }
                        else
                        {
                            list.SetSource(new ObservableCollection<string>(found.Select(target =>
                                TuiBackupModel.FormatTargetRow(target, TuiThemeManager.SupportsUnicode))));
                            list.SelectedItem = 0;
                        }
                        statusText = null;
                        UpdateDetail();
                    });
                }
                catch (OperationCanceledException)
                {
                    // Closing the screen cancels target discovery.
                }
                catch (Exception ex)
                {
                    app.Invoke(() =>
                    {
                        if (disposed || generation != loadGeneration) return;
                        targets = Array.Empty<TuiBackupTarget>();
                        selectedTarget = null;
                        list.SetSource(new ObservableCollection<string>());
                        list.SelectedItem = null;
                        statusText = context.L("Tui.Backup.Native.LoadFailed", ex.Message);
                        UpdateDetail();
                    });
                }
            }, CancellationToken.None);
        }

        modeButton.Accepted += (_, _) =>
        {
            mode = TuiBackupModel.NextMode(mode);
            statusText = null;
            UpdateDetail();
        };
        refreshButton.Accepted += (_, _) => LoadTargets();
        classicButton.Accepted += (_, _) =>
        {
            disposed = true;
            nextScreen = ScreenIds.Backup;
            app.RequestStop(window);
        };
        backButton.Accepted += (_, _) => Close();
        list.ValueChanged += (_, _) =>
        {
            var index = list.SelectedItem ?? -1;
            selectedTarget = index >= 0 && index < targets.Count ? targets[index] : null;
            UpdateDetail();
        };
        window.KeyDown += (_, key) =>
        {
            if (TuiDashboardShortcuts.Map(key.KeyCode) == TuiDashboardShortcut.Exit)
            {
                key.Handled = true;
                Close();
            }
        };

        LoadTargets();
#pragma warning disable CA2016
        app.Run(window);
#pragma warning restore CA2016
        disposed = true;
        await Task.CompletedTask;
        return nextScreen;
    }
}
