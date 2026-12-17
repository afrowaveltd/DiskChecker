using System.Collections.ObjectModel;
using System.Globalization;
using DiskChecker.Core.Interfaces;
using DiskChecker.Core.Models;
using DiskChecker.Core.Services;
using DiskChecker.TUI.Screens;
using DiskChecker.TUI.Services;
using Microsoft.Extensions.DependencyInjection;
using Terminal.Gui.App;
using Terminal.Gui.Drivers;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace DiskChecker.TUI.App;

/// <summary>Pure filtering/formatting for the native read-only analysis overview.</summary>
public static class TuiAnalysisModel
{
    public static IReadOnlyList<TestAnalysisSummary> Filter(
        IReadOnlyList<TestAnalysisSummary> summaries, string? query)
    {
        if (summaries == null || summaries.Count == 0) return Array.Empty<TestAnalysisSummary>();
        if (string.IsNullOrWhiteSpace(query)) return summaries;
        var needle = query.Trim();
        return summaries.Where(item =>
                item.DiskModel.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
                item.SerialNumber.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
                item.TestType.ToString().Contains(needle, StringComparison.OrdinalIgnoreCase) ||
                item.Grade.Contains(needle, StringComparison.OrdinalIgnoreCase))
            .ToArray();
    }

    public static string FormatRow(TestAnalysisSummary item, bool unicode = true)
    {
        var sep = TuiDashboardFormats.Separator(unicode);
        return string.Join(sep,
            item.StartedAt.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture),
            TuiFormats.Ellipsis(item.DiskModel, 24),
            item.TestType.ToString(),
            item.Grade,
            item.Score.ToString("F0", CultureInfo.InvariantCulture),
            item.TelemetrySampleCount.ToString(CultureInfo.InvariantCulture),
            item.AnomalyCount.ToString(CultureInfo.InvariantCulture),
            item.StallCount.ToString(CultureInfo.InvariantCulture));
    }

    public static IReadOnlyList<string> FormatOverview(
        TestAnalysisSummary summary,
        TestAnalysisData? data,
        SmartTrendReport? trends,
        TuiContext context)
    {
        ArgumentNullException.ThrowIfNull(summary);
        ArgumentNullException.ThrowIfNull(context);
        var na = context.L("Report.Label.NA");
        var lines = new List<string>
        {
            context.L("Tui.Analysis.Native.Disk",
                string.IsNullOrWhiteSpace(summary.DiskModel) ? na : summary.DiskModel,
                string.IsNullOrWhiteSpace(summary.SerialNumber) ? na : summary.SerialNumber),
            context.L("Tui.Analysis.Native.Summary",
                summary.TestType.ToString(),
                summary.Grade,
                summary.Score.ToString("F0", CultureInfo.InvariantCulture),
                TuiFormats.Duration(summary.Duration)),
            context.L("Tui.Analysis.Native.Counts",
                summary.TelemetrySampleCount.ToString(CultureInfo.InvariantCulture),
                summary.AnomalyCount.ToString(CultureInfo.InvariantCulture),
                summary.StallCount.ToString(CultureInfo.InvariantCulture),
                summary.SeekSampleCount.ToString(CultureInfo.InvariantCulture))
        };

        if (data == null)
        {
            lines.Add(context.L("Tui.Analysis.Native.NoData"));
            return lines;
        }

        lines.Add(context.L("Tui.Analysis.Native.Smart",
            string.IsNullOrWhiteSpace(data.SmartReport.Summary) ? na : data.SmartReport.Summary));
        lines.Add(trends == null
            ? context.L("Analysis.Smart.NoTrends")
            : context.L("Tui.Analysis.Native.Trends",
                string.IsNullOrWhiteSpace(trends.Summary)
                    ? context.L("Analysis.Smart.SnapshotCount", trends.SnapshotCount)
                    : trends.Summary));

        var anomalies = data.AnomalyEvents.OrderByDescending(a => a.SeverityScore).Take(5).ToArray();
        lines.Add(context.L("Tui.Analysis.Native.Anomalies", anomalies.Length.ToString(CultureInfo.InvariantCulture)));
        if (anomalies.Length == 0)
        {
            lines.Add("  " + context.L("Tui.Analysis.Events.None"));
        }
        else
        {
            for (int i = 0; i < anomalies.Length; i++)
            {
                var a = anomalies[i];
                var defect = string.IsNullOrWhiteSpace(a.DefectType) ? string.Empty : " · " + a.DefectType;
                lines.Add(context.L("Tui.Analysis.Native.AnomalyLine",
                    (i + 1).ToString(CultureInfo.InvariantCulture),
                    a.Phase.ToString(),
                    a.StartProgressPercent.ToString("F1", CultureInfo.InvariantCulture),
                    a.EndProgressPercent.ToString("F1", CultureInfo.InvariantCulture),
                    TuiFormats.Speed(a.AvgSpeedMBps),
                    TuiFormats.Speed(a.MaxSpeedMBps),
                    a.MaxDeviationPercent.ToString("F1", CultureInfo.InvariantCulture),
                    a.SeverityScore.ToString("F1", CultureInfo.InvariantCulture),
                    defect));
            }
        }

        var stalls = data.StallEvents.OrderByDescending(s => s.DurationMs).Take(5).ToArray();
        lines.Add(context.L("Tui.Analysis.Native.Stalls", stalls.Length.ToString(CultureInfo.InvariantCulture)));
        if (stalls.Length == 0)
        {
            lines.Add("  " + context.L("Tui.Analysis.Events.None"));
        }
        else
        {
            for (int i = 0; i < stalls.Length; i++)
            {
                var s = stalls[i];
                lines.Add(context.L("Tui.Analysis.Native.StallLine",
                    (i + 1).ToString(CultureInfo.InvariantCulture),
                    s.Phase.ToString(),
                    s.StartProgressPercent.ToString("F1", CultureInfo.InvariantCulture),
                    s.EndProgressPercent.ToString("F1", CultureInfo.InvariantCulture),
                    s.DurationMs.ToString("F1", CultureInfo.InvariantCulture),
                    TuiFormats.Bytes(s.BytesProcessed)));
            }
        }

        return lines;
    }
}

/// <summary>
/// Native read-only analysis overview for stored measurements: real summaries, anomaly and
/// stall top lists and SMART summary/trends. Charts, zoom and detailed event inspection
/// stay in the classic Analysis screen through the handoff.
/// </summary>
public static class TuiGuiAnalysis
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
            Title = context.L("Nav.Analysis"),
            X = 0, Y = 0, Width = Dim.Fill(), Height = Dim.Fill()
        };
        window.SetScheme(TuiGuiTheme.ToTerminalScheme(colors));

        var filterField = new TextField
        {
            Title = context.L("Tui.Analysis.Filter"),
            X = 1, Y = 0, Width = Dim.Fill(2), Height = 1
        };
        var list = new ListView
        {
            X = 0, Y = 1, Width = Dim.Fill(), Height = Dim.Percent(35),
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
            Text = context.L("Tui.Analysis.Native.Classic")
        };
        var closeButton = new Button
        {
            X = Pos.Right(classicButton) + 1, Y = 0,
            Text = context.L("Tui.Analysis.Native.Back"),
            IsDefault = true
        };
        actionsBody.Add(refreshButton, classicButton, closeButton);
        window.Add(actions);

        string? nextScreen = null;
        bool disposed = false;
        int loadGeneration = 0;
        int detailGeneration = 0;
        IReadOnlyList<TestAnalysisSummary> allSummaries = Array.Empty<TestAnalysisSummary>();
        IReadOnlyList<TestAnalysisSummary> filteredSummaries = Array.Empty<TestAnalysisSummary>();

        void Close()
        {
            disposed = true;
            nextScreen = null;
            app.RequestStop(window);
        }
        classicButton.Accepted += (_, _) =>
        {
            disposed = true;
            nextScreen = ScreenIds.Analysis;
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

        void LoadDetail(TestAnalysisSummary? summary)
        {
            if (summary == null)
            {
                detail.Text = context.L("Tui.Analysis.NoMatch");
                app.LayoutAndDraw();
                return;
            }

            var generation = ++detailGeneration;
            detail.Text = context.L("Tui.Analysis.LoadingDetail");
            app.LayoutAndDraw();
            _ = Task.Run(async () =>
            {
                try
                {
                    var (data, trends) = await context.UseScopedAsync(async services =>
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var analysis = services.GetRequiredService<ITestAnalysisDataService>();
                        var loaded = await analysis.GetAnalysisDataAsync(summary.TestSessionId, cancellationToken)
                            .ConfigureAwait(false);
                        SmartTrendReport? trendReport = null;
                        try
                        {
                            var trendService = context.GetService<SmartTrendService>();
                            if (trendService != null)
                                trendReport = await trendService.BuildTrendReportAsync(summary.DiskCardId, cancellationToken)
                                    .ConfigureAwait(false);
                        }
                        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException)
                        {
                            trendReport = null;
                        }
                        return (loaded, trendReport);
                    }).ConfigureAwait(false);

                    app.Invoke(() =>
                    {
                        if (disposed || generation != detailGeneration) return;
                        detail.Text = string.Join(Environment.NewLine,
                            TuiAnalysisModel.FormatOverview(summary, data, trends, context));
                        app.LayoutAndDraw();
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
                        if (disposed || generation != detailGeneration) return;
                        detail.Text = context.L("Tui.Analysis.LoadFailed", ex.Message);
                        app.LayoutAndDraw();
                    });
                }
            }, CancellationToken.None);
        }

        void UpdateDetail()
        {
            var index = list.SelectedItem ?? -1;
            LoadDetail(index >= 0 && index < filteredSummaries.Count ? filteredSummaries[index] : null);
        }

        void ApplyFilter()
        {
            filteredSummaries = TuiAnalysisModel.Filter(allSummaries, filterField.Text);
            if (filteredSummaries.Count == 0)
            {
                list.SetSource(new ObservableCollection<string>
                {
                    allSummaries.Count == 0
                        ? context.L("Tui.Analysis.Empty.Body")
                        : context.L("Tui.Analysis.NoMatch")
                });
                list.SelectedItem = null;
            }
            else
            {
                list.SetSource(new ObservableCollection<string>(filteredSummaries.Select(item =>
                    TuiAnalysisModel.FormatRow(item, TuiThemeManager.SupportsUnicode))));
                list.SelectedItem = 0;
            }
            UpdateDetail();
        }

        void LoadSummaries()
        {
            var generation = ++loadGeneration;
            detail.Text = context.L("Tui.Analysis.Loading");
            app.LayoutAndDraw();
            _ = Task.Run(async () =>
            {
                try
                {
                    var summaries = await context.UseScopedAsync(async services =>
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var repository = services.GetRequiredService<IDiskCardRepository>();
                        var analysis = services.GetRequiredService<ITestAnalysisDataService>();
                        var cards = await repository.GetAllAsync().ConfigureAwait(false);
                        var result = new List<TestAnalysisSummary>();
                        foreach (var card in cards.OrderBy(item => item.ModelName, StringComparer.OrdinalIgnoreCase))
                        {
                            var cardSummaries = await analysis.GetDiskAnalysisSummariesAsync(card.Id, cancellationToken)
                                .ConfigureAwait(false);
                            result.AddRange(cardSummaries);
                        }
                        return result
                            .OrderByDescending(item => item.StartedAt)
                            .ToArray();
                    }).ConfigureAwait(false);

                    app.Invoke(() =>
                    {
                        if (disposed || generation != loadGeneration) return;
                        allSummaries = summaries;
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
                        if (disposed || generation != loadGeneration) return;
                        allSummaries = Array.Empty<TestAnalysisSummary>();
                        filteredSummaries = allSummaries;
                        list.SetSource(new ObservableCollection<string>());
                        list.SelectedItem = null;
                        detail.Text = context.L("Tui.Analysis.LoadFailed", ex.Message);
                        app.LayoutAndDraw();
                    });
                }
            }, CancellationToken.None);
        }

        filterField.ValueChanged += (_, _) => ApplyFilter();
        list.ValueChanged += (_, _) => UpdateDetail();
        refreshButton.Accepted += (_, _) => LoadSummaries();

        LoadSummaries();
#pragma warning disable CA2016
        app.Run(window);
#pragma warning restore CA2016
        disposed = true;
        await Task.CompletedTask;
        return nextScreen;
    }
}
