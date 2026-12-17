using System.Collections.ObjectModel;
using System.Globalization;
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

/// <summary>One stored test session formatted for the native reports overview.</summary>
public sealed record TuiReportEntry(
    int TestSessionId,
    int CardId,
    DateTime TestDate,
    string DateText,
    string Model,
    string Serial,
    string TestType,
    string Grade,
    double Score,
    int Errors,
    TestResult Result,
    TimeSpan Duration,
    long BytesWritten,
    long BytesRead,
    double AverageWrite,
    double MinWrite,
    double MaxWrite,
    double AverageRead,
    double MinRead,
    double MaxRead,
    int WriteErrors,
    int ReadErrors,
    int VerificationErrors,
    int? StartTemperature,
    int? MaxTemperature,
    double? AverageTemperature);

/// <summary>Pure filtering/formatting for the native report overview.</summary>
public static class TuiReportsModel
{
    public static IReadOnlyList<TuiReportEntry> Filter(IReadOnlyList<TuiReportEntry> entries, string? query)
    {
        if (entries == null || entries.Count == 0) return Array.Empty<TuiReportEntry>();
        if (string.IsNullOrWhiteSpace(query)) return entries;

        var needle = query.Trim();
        return entries.Where(entry =>
                entry.Model.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
                entry.Serial.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
                entry.TestType.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
                entry.Grade.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
                entry.DateText.Contains(needle, StringComparison.OrdinalIgnoreCase))
            .ToArray();
    }

    public static string FormatRow(TuiReportEntry entry, bool unicode = true)
    {
        var sep = TuiDashboardFormats.Separator(unicode);
        return string.Join(sep,
            entry.DateText,
            TuiFormats.Ellipsis(entry.Model, 22),
            entry.TestType,
            entry.Grade,
            entry.Score.ToString("F0", CultureInfo.InvariantCulture),
            entry.Errors.ToString(CultureInfo.InvariantCulture));
    }

    public static IReadOnlyList<string> FormatDetail(TuiReportEntry entry, TuiContext context)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(context);
        var na = context.L("Report.Label.NA");
        return new[]
        {
            context.L("Report.Kpi.Result", entry.Result.ToString(), entry.Grade,
                entry.Score.ToString("F0", CultureInfo.InvariantCulture)),
            context.L("Report.Kpi.Write",
                TuiFormats.Speed(entry.AverageWrite),
                TuiFormats.Speed(entry.MinWrite),
                TuiFormats.Speed(entry.MaxWrite)),
            context.L("Report.Kpi.Read",
                TuiFormats.Speed(entry.AverageRead),
                TuiFormats.Speed(entry.MinRead),
                TuiFormats.Speed(entry.MaxRead)),
            context.L("Report.Kpi.Data", TuiFormats.Bytes(entry.BytesWritten),
                TuiFormats.Bytes(entry.BytesRead)),
            context.L("Report.Kpi.Duration", TuiFormats.Duration(entry.Duration)),
            context.L("Report.Kpi.Temperature",
                entry.StartTemperature.HasValue ? TuiFormats.Temperature(entry.StartTemperature) : na,
                entry.AverageTemperature.HasValue
                    ? TuiFormats.Temperature((int)Math.Round(entry.AverageTemperature.Value, MidpointRounding.AwayFromZero))
                    : na,
                entry.MaxTemperature.HasValue ? TuiFormats.Temperature(entry.MaxTemperature) : na),
            context.L("Report.Kpi.Errors",
                entry.WriteErrors.ToString(CultureInfo.InvariantCulture),
                entry.ReadErrors.ToString(CultureInfo.InvariantCulture),
                entry.VerificationErrors.ToString(CultureInfo.InvariantCulture)),
        };
    }
}

/// <summary>
/// Native read-only reports overview with real stored sessions, live text filter and
/// KPI detail. Full report export, certificate PDF and deletion stay available through
/// the classic Reports screen handoff.
/// </summary>
public static class TuiGuiReports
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
            Title = context.L("Report.Title"),
            X = 0, Y = 0, Width = Dim.Fill(), Height = Dim.Fill()
        };
        window.SetScheme(TuiGuiTheme.ToTerminalScheme(colors));

        var filterField = new TextField
        {
            Title = context.L("Tui.Reports.Filter"),
            X = 1, Y = 0, Width = Dim.Fill(2), Height = 1
        };
        var list = new ListView
        {
            X = 0, Y = 1, Width = Dim.Fill(), Height = Dim.Percent(50),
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
            Text = context.L("Tui.Reports.Classic")
        };
        var closeButton = new Button
        {
            X = Pos.Right(classicButton) + 1, Y = 0,
            Text = context.L("Tui.Reports.Back"),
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
            nextScreen = ScreenIds.Report;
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

        IReadOnlyList<TuiReportEntry> allEntries = Array.Empty<TuiReportEntry>();
        IReadOnlyList<TuiReportEntry> filteredEntries = Array.Empty<TuiReportEntry>();
        int loadGeneration = 0;

        void UpdateDetail()
        {
            var index = list.SelectedItem ?? -1;
            if (index < 0 || index >= filteredEntries.Count)
            {
                detail.Text = context.L("Tui.Reports.NoMatch");
                app.LayoutAndDraw();
                return;
            }

            detail.Text = string.Join(Environment.NewLine,
                TuiReportsModel.FormatDetail(filteredEntries[index], context));
            app.LayoutAndDraw();
        }

        void ApplyFilter()
        {
            filteredEntries = TuiReportsModel.Filter(allEntries, filterField.Text);
            if (filteredEntries.Count == 0)
            {
                list.SetSource(new ObservableCollection<string>
                {
                    allEntries.Count == 0 ? context.L("Report.Empty") : context.L("Tui.Reports.NoMatch")
                });
                list.SelectedItem = null;
            }
            else
            {
                list.SetSource(new ObservableCollection<string>(filteredEntries.Select(entry =>
                    TuiReportsModel.FormatRow(entry, TuiThemeManager.SupportsUnicode))));
                list.SelectedItem = 0;
            }
            UpdateDetail();
        }

        void LoadRows()
        {
            var generation = ++loadGeneration;
            detail.Text = context.L("Tui.Reports.Loading");
            app.LayoutAndDraw();
            _ = Task.Run(async () =>
            {
                try
                {
                    var rows = await context.UseScopedAsync(async services =>
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var repository = services.GetRequiredService<IDiskCardRepository>();
                        var result = new List<TuiReportEntry>();
                        var cards = await repository.GetAllAsync().ConfigureAwait(false);
                        foreach (var card in cards)
                        {
                            var sessions = await repository.GetTestSessionsAsync(card.Id).ConfigureAwait(false);
                            foreach (var session in sessions)
                            {
                                result.Add(new TuiReportEntry(
                                    session.Id,
                                    card.Id,
                                    session.StartedAt,
                                    session.StartedAt.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture),
                                    card.ModelName,
                                    card.SerialNumber,
                                    session.TestType.ToString(),
                                    session.Grade,
                                    session.Score,
                                    session.ErrorCount,
                                    session.Result,
                                    session.Duration,
                                    session.BytesWritten,
                                    session.BytesRead,
                                    session.AverageWriteSpeedMBps,
                                    session.MinWriteSpeedMBps,
                                    session.MaxWriteSpeedMBps,
                                    session.AverageReadSpeedMBps,
                                    session.MinReadSpeedMBps,
                                    session.MaxReadSpeedMBps,
                                    session.WriteErrors,
                                    session.ReadErrors,
                                    session.VerificationErrors,
                                    session.StartTemperature,
                                    session.MaxTemperature,
                                    session.AverageTemperature));
                            }
                        }
                        return result.OrderByDescending(row => row.TestDate).ToArray();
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
                        allEntries = Array.Empty<TuiReportEntry>();
                        filteredEntries = allEntries;
                        list.SetSource(new ObservableCollection<string> { context.L("Report.Empty") });
                        list.SelectedItem = null;
                        detail.Text = context.L("Tui.Reports.LoadFailed", ex.Message);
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
