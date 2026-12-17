using System.Collections.ObjectModel;
using System.Globalization;
using DiskChecker.Application.Services;
using DiskChecker.Core.Interfaces;
using DiskChecker.Core.Models;
using DiskChecker.TUI.Screens;
using DiskChecker.TUI.Services;
using Microsoft.Extensions.DependencyInjection;
using Terminal.Gui.App;
using Terminal.Gui.Drivers;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace DiskChecker.TUI.App;

/// <summary>One history row (test report or legacy historical test) for the native browser.</summary>
public sealed record TuiHistoryEntry(
    Guid ReportId,
    DateTime TestDate,
    string DateText,
    string Disk,
    string TestType,
    string Grade,
    int Score,
    int Errors,
    string SerialNumber,
    string Health,
    string? DurationText,
    string? Notes);

/// <summary>Pure filtering/formatting for the native test history overview.</summary>
public static class TuiHistoryModel
{
    public static IReadOnlyList<TuiHistoryEntry> Filter(IReadOnlyList<TuiHistoryEntry> entries, string? query)
    {
        if (entries == null || entries.Count == 0) return Array.Empty<TuiHistoryEntry>();
        if (string.IsNullOrWhiteSpace(query)) return entries;
        var needle = query.Trim();
        return entries.Where(entry =>
                entry.Disk.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
                entry.SerialNumber.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
                entry.TestType.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
                entry.Grade.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
                entry.DateText.Contains(needle, StringComparison.OrdinalIgnoreCase))
            .ToArray();
    }

    public static string FormatRow(TuiHistoryEntry entry, bool unicode = true)
    {
        var sep = TuiDashboardFormats.Separator(unicode);
        return string.Join(sep,
            entry.DateText,
            TuiFormats.Ellipsis(entry.Disk, 24),
            entry.TestType,
            entry.Grade,
            entry.Score.ToString(CultureInfo.InvariantCulture),
            entry.Errors.ToString(CultureInfo.InvariantCulture));
    }

    public static IReadOnlyList<string> FormatDetail(TuiHistoryEntry entry, TuiContext context)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(context);
        var na = context.L("Report.Label.NA");
        var lines = new List<string>
        {
            context.L("History.Detail.Date", string.IsNullOrWhiteSpace(entry.DateText) ? na : entry.DateText),
            context.L("History.Detail.Disk", string.IsNullOrWhiteSpace(entry.Disk) ? na : entry.Disk),
            context.L("History.Detail.Type", string.IsNullOrWhiteSpace(entry.TestType) ? na : entry.TestType),
            context.L("History.Detail.Rating", entry.Grade,
                entry.Score.ToString(CultureInfo.InvariantCulture)),
            context.L("History.Detail.Health", string.IsNullOrWhiteSpace(entry.Health) ? na : entry.Health),
            context.L("History.Detail.Errors", entry.Errors.ToString(CultureInfo.InvariantCulture)),
            context.L("History.Detail.Duration",
                string.IsNullOrWhiteSpace(entry.DurationText) ? na : entry.DurationText),
        };
        if (!string.IsNullOrWhiteSpace(entry.SerialNumber))
            lines.Add(context.L("Tui.History.Detail.Serial", entry.SerialNumber));
        if (!string.IsNullOrWhiteSpace(entry.Notes))
            lines.Add(context.L("History.Detail.Notes", entry.Notes!));
        return lines;
    }
}

/// <summary>
/// Native read-only test history browser loading real reports (or legacy history when no
/// reports exist) from the shared history services. Detail/certificate, delete and clear
/// remain available through the classic History screen handoff.
/// </summary>
public static class TuiGuiHistory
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
            Title = context.L("Nav.History"),
            X = 0, Y = 0, Width = Dim.Fill(), Height = Dim.Fill()
        };
        window.SetScheme(TuiGuiTheme.ToTerminalScheme(colors));

        var filterField = new TextField
        {
            Title = context.L("Tui.History.Filter"),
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
            Text = context.L("Tui.History.Classic")
        };
        var closeButton = new Button
        {
            X = Pos.Right(classicButton) + 1, Y = 0,
            Text = context.L("Tui.History.Back"),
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
            nextScreen = ScreenIds.History;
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

        IReadOnlyList<TuiHistoryEntry> allEntries = Array.Empty<TuiHistoryEntry>();
        IReadOnlyList<TuiHistoryEntry> filteredEntries = Array.Empty<TuiHistoryEntry>();
        int loadGeneration = 0;

        void UpdateDetail()
        {
            var index = list.SelectedItem ?? -1;
            if (index < 0 || index >= filteredEntries.Count)
            {
                detail.Text = context.L("Tui.History.NoMatch");
                app.LayoutAndDraw();
                return;
            }
            detail.Text = string.Join(Environment.NewLine,
                TuiHistoryModel.FormatDetail(filteredEntries[index], context));
            app.LayoutAndDraw();
        }

        void ApplyFilter()
        {
            filteredEntries = TuiHistoryModel.Filter(allEntries, filterField.Text);
            if (filteredEntries.Count == 0)
            {
                list.SetSource(new ObservableCollection<string>
                {
                    allEntries.Count == 0 ? context.L("History.Empty") : context.L("Tui.History.NoMatch")
                });
                list.SelectedItem = null;
            }
            else
            {
                list.SetSource(new ObservableCollection<string>(filteredEntries.Select(entry =>
                    TuiHistoryModel.FormatRow(entry, TuiThemeManager.SupportsUnicode))));
                list.SelectedItem = 0;
            }
            UpdateDetail();
        }

        void LoadRows()
        {
            var generation = ++loadGeneration;
            detail.Text = context.L("Tui.History.Loading");
            app.LayoutAndDraw();
            _ = Task.Run(async () =>
            {
                try
                {
                    var rows = await context.UseScopedAsync(async services =>
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var testHistory = services.GetRequiredService<TestHistoryService>();
                        var legacyHistory = services.GetRequiredService<HistoryService>();
                        var reports = await testHistory.GetAllTestReportsAsync().ConfigureAwait(false);
                        if (reports.Count == 0)
                        {
                            var historical = await legacyHistory.GetHistoryAsync(cancellationToken)
                                .ConfigureAwait(false);
                            return historical
                                .Select(test => new TuiHistoryEntry(
                                    test.Id,
                                    test.TestDate,
                                    test.TestDate.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture),
                                    test.DiskName,
                                    test.TestType,
                                    string.IsNullOrWhiteSpace(test.Grade) ? "?" : test.Grade,
                                    test.Score,
                                    test.ErrorCount,
                                    test.SerialNumber ?? string.Empty,
                                    string.IsNullOrWhiteSpace(test.HealthAssessment) ? "Unknown" : test.HealthAssessment,
                                    TuiFormats.Duration(TimeSpan.FromSeconds(test.Duration)),
                                    test.Notes))
                                .OrderByDescending(row => row.TestDate)
                                .ToArray();
                        }

                        return reports
                            .Select(report => new TuiHistoryEntry(
                                report.ReportId,
                                report.TestDate,
                                report.TestDate.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture),
                                report.DriveModel,
                                report.TestType,
                                report.Grade,
                                report.Score,
                                report.Errors,
                                report.SerialNumber,
                                TuiFormats.HealthStatus(report.Grade),
                                null,
                                null))
                            .OrderByDescending(row => row.TestDate)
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
                        allEntries = Array.Empty<TuiHistoryEntry>();
                        filteredEntries = allEntries;
                        list.SetSource(new ObservableCollection<string>());
                        list.SelectedItem = null;
                        detail.Text = context.L("Tui.History.LoadFailed", ex.Message);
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
