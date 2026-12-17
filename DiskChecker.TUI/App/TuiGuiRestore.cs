using System.Collections.ObjectModel;
using DiskChecker.TUI.Screens;
using DiskChecker.TUI.Services;
using Terminal.Gui.App;
using Terminal.Gui.Drivers;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace DiskChecker.TUI.App;

/// <summary>One discovered disk-image backup shown by the native restore overview.</summary>
public sealed record TuiRestoreEntry(
    string BackupRoot,
    string ManifestPath,
    string SourceDrive,
    string SourceModel,
    string BackupDate,
    string Mode,
    long TotalBytes,
    int Parts,
    long UnreadableBytes,
    string? Sha256,
    string? ImagePath);

/// <summary>Pure filtering/formatting for the read-only native restore overview.</summary>
public static class TuiRestoreModel
{
    public static TuiRestoreEntry FromDiscovered(TuiDiscoveredBackup backup)
    {
        ArgumentNullException.ThrowIfNull(backup);
        return new TuiRestoreEntry(
            backup.BackupRoot,
            backup.ManifestPath,
            backup.SourceDrive,
            backup.SourceModel,
            backup.BackupDate,
            backup.Mode,
            backup.TotalBytes,
            backup.Parts,
            backup.UnreadableBytes,
            backup.Sha256,
            backup.ImagePath);
    }

    public static IReadOnlyList<TuiRestoreEntry> Filter(IReadOnlyList<TuiRestoreEntry> entries, string? query)
    {
        if (entries == null || entries.Count == 0) return Array.Empty<TuiRestoreEntry>();
        if (string.IsNullOrWhiteSpace(query)) return entries;
        var needle = query.Trim();
        return entries.Where(entry =>
                entry.SourceModel.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
                entry.SourceDrive.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
                entry.BackupDate.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
                entry.Mode.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
                entry.BackupRoot.Contains(needle, StringComparison.OrdinalIgnoreCase))
            .ToArray();
    }

    public static string FormatRow(TuiRestoreEntry entry, bool unicode = true)
    {
        var sep = TuiDashboardFormats.Separator(unicode);
        return string.Join(sep,
            TuiFormats.Ellipsis(entry.SourceModel, 24),
            TuiFormats.Ellipsis(entry.BackupDate, 19),
            entry.Mode,
            TuiFormats.DecimalSize(entry.TotalBytes),
            entry.Parts.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    public static IReadOnlyList<string> FormatDetail(TuiRestoreEntry entry, TuiContext context)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(context);
        var na = context.L("Report.Label.NA");
        var yes = context.L("Tui.Certificates.Detail.Yes");
        var no = context.L("Tui.Certificates.Detail.No");
        return new[]
        {
            context.L("Tui.Restore.Detail.Model", string.IsNullOrWhiteSpace(entry.SourceModel) ? na : entry.SourceModel),
            context.L("Tui.Restore.Detail.Drive", string.IsNullOrWhiteSpace(entry.SourceDrive) ? na : entry.SourceDrive),
            context.L("Tui.Restore.Detail.Date", string.IsNullOrWhiteSpace(entry.BackupDate) ? na : entry.BackupDate),
            context.L("Tui.Restore.Detail.Mode", string.IsNullOrWhiteSpace(entry.Mode) ? na : entry.Mode),
            context.L("Tui.Restore.Detail.Size", TuiFormats.DecimalSize(entry.TotalBytes)),
            context.L("Tui.Restore.Detail.Parts", entry.Parts.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            context.L("Tui.Restore.Detail.Unreadable", TuiFormats.DecimalSize(entry.UnreadableBytes)),
            context.L("Tui.Restore.Detail.Sha256", string.IsNullOrWhiteSpace(entry.Sha256) ? na : entry.Sha256!),
            context.L("Tui.Restore.Detail.Image", string.IsNullOrWhiteSpace(entry.ImagePath) ? no : yes),
            context.L("Tui.Restore.Detail.Root", string.IsNullOrWhiteSpace(entry.BackupRoot) ? na : entry.BackupRoot),
        };
    }
}

/// <summary>
/// Native read-only overview of disk-image backups discovered on attached volumes. Native
/// mode never writes to a disk: actual restore and manual manifest selection stay in the
/// classic Restore screen with its double confirmation and verification.
/// </summary>
public static class TuiGuiRestore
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
            Title = context.L("Nav.Restore"),
            X = 0, Y = 0, Width = Dim.Fill(), Height = Dim.Fill()
        };
        window.SetScheme(TuiGuiTheme.ToTerminalScheme(colors));

        var filterField = new TextField
        {
            Title = context.L("Tui.Restore.Filter"),
            X = 1, Y = 0, Width = Dim.Fill(2), Height = 1
        };
        var list = new ListView
        {
            X = 0, Y = 1, Width = Dim.Fill(), Height = Dim.Percent(45),
            CanFocus = true
        };
        var detail = new Label
        {
            X = 1, Y = Pos.Bottom(list), Width = Dim.Fill(2), Height = Dim.Fill(5)
        };
        window.Add(filterField, list, detail);

        var actions = new FrameView
        {
            X = 0, Y = Pos.AnchorEnd(4), Width = Dim.Fill(), Height = 4
        };
        var actionsBody = TuiGuiLayout.CreateBody(actions);
        var refreshButton = new Button
        {
            X = 1, Y = 0,
            Text = context.L("Common.Refresh")
        };
        var classicButton = new Button
        {
            X = Pos.Right(refreshButton) + 1, Y = 0,
            Text = context.L("Tui.Restore.Classic")
        };
        var closeButton = new Button
        {
            X = Pos.Right(classicButton) + 1, Y = 0,
            Text = context.L("Tui.Restore.Back"),
            IsDefault = true
        };
        actionsBody.Add(refreshButton, classicButton, closeButton);
        window.Add(actions);

        string? nextScreen = null;
        void Close()
        {
            nextScreen = null;
            app.RequestStop(window);
        }
        classicButton.Accepted += (_, _) =>
        {
            nextScreen = ScreenIds.Restore;
            app.RequestStop(window);
        };
        closeButton.Accepted += (_, _) => Close();
        window.KeyDown += (_, key) =>
        {
            if (TuiDashboardShortcuts.Map(key.KeyCode) == TuiDashboardShortcut.Exit)
            {
                key.Handled = true;
                Close();
            }
        };

        IReadOnlyList<TuiRestoreEntry> allEntries = Array.Empty<TuiRestoreEntry>();
        IReadOnlyList<TuiRestoreEntry> filteredEntries = Array.Empty<TuiRestoreEntry>();
        int loadGeneration = 0;

        void UpdateDetail()
        {
            var index = list.SelectedItem ?? -1;
            if (index < 0 || index >= filteredEntries.Count)
            {
                detail.Text = context.L("Tui.Restore.NoMatch");
                app.LayoutAndDraw();
                return;
            }
            detail.Text = string.Join(Environment.NewLine,
                TuiRestoreModel.FormatDetail(filteredEntries[index], context));
            app.LayoutAndDraw();
        }

        void ApplyFilter()
        {
            filteredEntries = TuiRestoreModel.Filter(allEntries, filterField.Text);
            if (filteredEntries.Count == 0)
            {
                list.SetSource(new ObservableCollection<string>
                {
                    allEntries.Count == 0
                        ? context.L("Tui.Restore.NoBackups")
                        : context.L("Tui.Restore.NoMatch")
                });
                list.SelectedItem = null;
            }
            else
            {
                list.SetSource(new ObservableCollection<string>(filteredEntries.Select(entry =>
                    TuiRestoreModel.FormatRow(entry, TuiThemeManager.SupportsUnicode))));
                list.SelectedItem = 0;
            }
            UpdateDetail();
        }

        void LoadRows()
        {
            var generation = ++loadGeneration;
            detail.Text = context.L("Tui.Restore.Loading");
            app.LayoutAndDraw();
            _ = Task.Run(async () =>
            {
                try
                {
                    var rows = await Task.Run(() => TuiImageBackupService.ScanBackups()
                        .Select(TuiRestoreModel.FromDiscovered)
                        .ToArray(), cancellationToken).ConfigureAwait(false);
                    app.Invoke(() =>
                    {
                        if (generation != loadGeneration) return;
                        allEntries = rows;
                        ApplyFilter();
                    });
                }
                catch (OperationCanceledException)
                {
                    // Closing the screen cancels the scan.
                }
                catch (Exception ex)
                {
                    app.Invoke(() =>
                    {
                        if (generation != loadGeneration) return;
                        allEntries = Array.Empty<TuiRestoreEntry>();
                        filteredEntries = allEntries;
                        list.SetSource(new ObservableCollection<string>());
                        list.SelectedItem = null;
                        detail.Text = context.L("Tui.Restore.LoadFailed", ex.Message);
                        app.LayoutAndDraw();
                    });
                }
            }, CancellationToken.None);
        }

        filterField.ValueChanged += (_, _) => ApplyFilter();
        list.ValueChanged += (_, _) => UpdateDetail();
        refreshButton.Accepted += (_, _) => LoadRows();

        LoadRows();
#pragma warning disable CA2016
        app.Run(window);
#pragma warning restore CA2016
        await Task.CompletedTask;
        return nextScreen;
    }
}
