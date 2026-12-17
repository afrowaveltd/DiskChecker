using System.Collections.ObjectModel;
using System.Globalization;
using DiskChecker.Core.Interfaces;
using DiskChecker.TUI.Screens;
using DiskChecker.TUI.Services;
using Microsoft.Extensions.DependencyInjection;
using Terminal.Gui.App;
using Terminal.Gui.Drivers;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace DiskChecker.TUI.App;

/// <summary>One persisted disk card formatted for the native cards overview.</summary>
public sealed record TuiCardEntry(
    int Id,
    string Model,
    string Serial,
    string DevicePath,
    string DiskType,
    string Interface,
    long Capacity,
    string Grade,
    double Score,
    int TestCount,
    DateTime CreatedAt,
    DateTime LastTestedAt,
    bool IsArchived,
    bool IsLocked,
    string? ArchiveReason,
    string? Notes);

/// <summary>Pure filtering/formatting helpers for the native disk cards overview.</summary>
public static class TuiCardsModel
{
    public static IReadOnlyList<TuiCardEntry> Filter(IReadOnlyList<TuiCardEntry> entries, string? query)
    {
        if (entries == null || entries.Count == 0) return Array.Empty<TuiCardEntry>();
        if (string.IsNullOrWhiteSpace(query)) return entries;
        var needle = query.Trim();
        return entries.Where(entry =>
                entry.Model.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
                entry.Serial.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
                (entry.Notes?.Contains(needle, StringComparison.OrdinalIgnoreCase) ?? false) ||
                entry.Grade.Contains(needle, StringComparison.OrdinalIgnoreCase))
            .ToArray();
    }

    public static string FormatRow(TuiCardEntry entry, TuiContext context, bool unicode = true)
    {
        ArgumentNullException.ThrowIfNull(context);
        var sep = TuiDashboardFormats.Separator(unicode);
        var cells = new List<string>
        {
            TuiFormats.Ellipsis(entry.Model, 22),
            TuiFormats.Ellipsis(entry.Serial, 16),
            TuiFormats.Capacity(entry.Capacity),
            entry.Grade,
            entry.Score.ToString("F0", CultureInfo.InvariantCulture),
            entry.TestCount.ToString(CultureInfo.InvariantCulture),
            FormatDate(entry.LastTestedAt, context)
        };
        if (entry.IsArchived) cells.Add(context.L("Tui.Cards.ArchivedTag"));
        if (entry.IsLocked) cells.Add(context.L("Tui.Cards.LockedTag"));
        return string.Join(sep, cells);
    }

    public static IReadOnlyList<string> FormatDetail(TuiCardEntry entry, TuiContext context)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(context);
        var na = context.L("Report.Label.NA");
        var yes = context.L("Tui.Certificates.Detail.Yes");
        var no = context.L("Tui.Certificates.Detail.No");
        var lines = new List<string?>
        {
            context.L("Tui.Dashboard.Detail.Name", string.IsNullOrWhiteSpace(entry.Model) ? na : entry.Model),
            context.L("Tui.Dashboard.Detail.Serial", string.IsNullOrWhiteSpace(entry.Serial) ? na : entry.Serial),
            context.L("Tui.Cards.Detail.Path", string.IsNullOrWhiteSpace(entry.DevicePath) ? na : entry.DevicePath),
            context.L("Tui.Dashboard.Detail.Capacity", TuiFormats.Capacity(entry.Capacity)),
            context.L("Tui.Cards.Detail.Type",
                string.IsNullOrWhiteSpace(entry.DiskType) ? na : entry.DiskType,
                string.IsNullOrWhiteSpace(entry.Interface) ? na : entry.Interface),
            context.L("Tui.Cards.Detail.Grade", entry.Grade,
                entry.Score.ToString("F0", CultureInfo.InvariantCulture)),
            context.L("Tui.Cards.Detail.Tests", entry.TestCount.ToString(CultureInfo.InvariantCulture)),
            context.L("Tui.Cards.Detail.Created", FormatDate(entry.CreatedAt, context)),
            context.L("Tui.Cards.Detail.LastTested", FormatDate(entry.LastTestedAt, context)),
            context.L("Tui.Cards.Detail.Archived", entry.IsArchived ? yes : no),
            !string.IsNullOrWhiteSpace(entry.ArchiveReason)
                ? context.L("Tui.Cards.Detail.ArchiveReason", entry.ArchiveReason!)
                : null,
            !string.IsNullOrWhiteSpace(entry.Notes)
                ? context.L("Tui.Cards.Detail.Notes", entry.Notes!)
                : null,
        };
        return lines.Where(line => line != null).Select(line => line!).ToArray();
    }

    public static void SynchronizeSelection(TuiContext context, TuiCardEntry? entry)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (entry != null) context.Selection.SelectedDiskCardId = entry.Id;
    }

    private static string FormatDate(DateTime value, TuiContext context) =>
        value == default
            ? context.L("Report.Label.NA")
            : value.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture);
}

/// <summary>
/// Native read-only disk card browser loading real persisted cards from the database.
/// Archive/restore, notes, certificates, card detail and duplicate maintenance stay
/// available through the classic cards screen handoff.
/// </summary>
public static class TuiGuiCards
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
            Title = context.L("Nav.DiskCards"),
            X = 0, Y = 0, Width = Dim.Fill(), Height = Dim.Fill()
        };
        window.SetScheme(TuiGuiTheme.ToTerminalScheme(colors));

        var filterField = new TextField
        {
            Title = context.L("Tui.Cards.Filter"),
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
            Text = context.L("Tui.Cards.Classic")
        };
        var closeButton = new Button
        {
            X = Pos.Right(classicButton) + 1, Y = 0,
            Text = context.L("Tui.Cards.Back"),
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
            nextScreen = ScreenIds.DiskCards;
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

        IReadOnlyList<TuiCardEntry> allEntries = Array.Empty<TuiCardEntry>();
        IReadOnlyList<TuiCardEntry> filteredEntries = Array.Empty<TuiCardEntry>();
        int loadGeneration = 0;

        void UpdateDetail()
        {
            var index = list.SelectedItem ?? -1;
            if (index < 0 || index >= filteredEntries.Count)
            {
                detail.Text = context.L("Tui.Cards.NoMatch");
                app.LayoutAndDraw();
                return;
            }
            TuiCardsModel.SynchronizeSelection(context, filteredEntries[index]);
            detail.Text = string.Join(Environment.NewLine,
                TuiCardsModel.FormatDetail(filteredEntries[index], context));
            app.LayoutAndDraw();
        }

        void ApplyFilter()
        {
            filteredEntries = TuiCardsModel.Filter(allEntries, filterField.Text);
            if (filteredEntries.Count == 0)
            {
                list.SetSource(new ObservableCollection<string>
                {
                    allEntries.Count == 0 ? context.L("Report.Empty") : context.L("Tui.Cards.NoMatch")
                });
                list.SelectedItem = null;
            }
            else
            {
                list.SetSource(new ObservableCollection<string>(filteredEntries.Select(entry =>
                    TuiCardsModel.FormatRow(entry, context, TuiThemeManager.SupportsUnicode))));
                list.SelectedItem = 0;
            }
            UpdateDetail();
        }

        void LoadRows()
        {
            var generation = ++loadGeneration;
            detail.Text = context.L("Tui.Cards.Loading");
            app.LayoutAndDraw();
            _ = Task.Run(async () =>
            {
                try
                {
                    var rows = await context.UseScopedAsync(async services =>
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var repository = services.GetRequiredService<IDiskCardRepository>();
                        var cards = await repository.GetAllAsync().ConfigureAwait(false);
                        return cards
                            .OrderByDescending(card => card.LastTestedAt)
                            .Select(card => new TuiCardEntry(
                                card.Id,
                                card.ModelName,
                                card.SerialNumber,
                                card.DevicePath,
                                card.DiskType,
                                card.InterfaceType,
                                card.Capacity,
                                card.OverallGrade,
                                card.OverallScore,
                                card.TestCount,
                                card.CreatedAt,
                                card.LastTestedAt,
                                card.IsArchived,
                                card.IsLocked,
                                card.ArchiveReason,
                                card.Notes))
                            .ToArray();
                    }).ConfigureAwait(false);

                    app.Invoke(() =>
                    {
                        if (generation != loadGeneration) return;
                        allEntries = rows;
                        ApplyFilter();
                    });
                }
                catch (OperationCanceledException)
                {
                    // Closing the screen cancels the load.
                }
                catch (Exception ex)
                {
                    app.Invoke(() =>
                    {
                        if (generation != loadGeneration) return;
                        allEntries = Array.Empty<TuiCardEntry>();
                        filteredEntries = allEntries;
                        list.SetSource(new ObservableCollection<string>());
                        list.SelectedItem = null;
                        detail.Text = context.L("Tui.Cards.LoadFailed", ex.Message);
                        app.LayoutAndDraw();
                    });
                }
            }, cancellationToken);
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
