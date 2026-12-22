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

/// <summary>Tested disk card offered in the native two-disk comparison screen.</summary>
public sealed record TuiComparisonCard(
    int Id,
    string Model,
    string Serial,
    string Grade,
    double Score,
    int TestCount,
    long Capacity);

/// <summary>Pure filtering/formatting for the native two-disk comparison screen.</summary>
public static class TuiComparisonModel
{
    public static TuiComparisonCard FromCard(DiskCard card)
    {
        ArgumentNullException.ThrowIfNull(card);
        return new TuiComparisonCard(
            card.Id, card.ModelName, card.SerialNumber, card.OverallGrade,
            card.OverallScore, card.TestCount, card.Capacity);
    }

    public static IReadOnlyList<TuiComparisonCard> Filter(
        IReadOnlyList<TuiComparisonCard> cards, string? query)
    {
        if (cards == null || cards.Count == 0) return Array.Empty<TuiComparisonCard>();
        if (string.IsNullOrWhiteSpace(query)) return cards;
        var needle = query.Trim();
        return cards.Where(card =>
                card.Model.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
                card.Serial.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
                card.Grade.Contains(needle, StringComparison.OrdinalIgnoreCase))
            .ToArray();
    }

    public static string FormatRow(TuiComparisonCard card, bool unicode = true)
    {
        var sep = TuiDashboardFormats.Separator(unicode);
        return string.Join(sep,
            TuiFormats.Ellipsis(card.Model, 24),
            TuiFormats.Ellipsis(card.Serial, 16),
            card.Grade,
            card.Score.ToString("F0", CultureInfo.InvariantCulture),
            card.TestCount.ToString(CultureInfo.InvariantCulture),
            TuiFormats.Capacity(card.Capacity));
    }

    public static IReadOnlyList<string> FormatResults(
        IReadOnlyList<DiskComparisonResult> results, TuiContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (results == null || results.Count == 0) return Array.Empty<string>();
        var na = context.L("Report.Label.NA");
        var lines = new List<string>();
        foreach (var result in results.OrderBy(r => r.Rank))
        {
            var write = result.HasWriteMeasurement ? TuiFormats.Speed(result.AvgWriteSpeed) : na;
            var read = result.HasReadMeasurement ? TuiFormats.Speed(result.AvgReadSpeed) : na;
            lines.Add(context.L("Tui.Comparison.ResultLine",
                result.Rank.ToString(CultureInfo.InvariantCulture),
                result.Disk?.ModelName ?? na,
                result.Grade,
                result.Score.ToString("F0", CultureInfo.InvariantCulture),
                write,
                read,
                result.ErrorCount.ToString(CultureInfo.InvariantCulture)));
            if (!string.IsNullOrWhiteSpace(result.Recommendation))
                lines.Add("  " + context.L("Tui.Comparison.Recommendation", result.Recommendation));
        }
        return lines;
    }

    public static IReadOnlyList<string> FormatPerformance(
        PerformanceComparison comparison, TuiContext context)
    {
        ArgumentNullException.ThrowIfNull(comparison);
        ArgumentNullException.ThrowIfNull(context);
        var lines = new List<string>
        {
            context.L("Tui.Comparison.Performance.Faster", comparison.FasterDisk),
            context.L("Tui.Comparison.Performance.WriteDifference",
                comparison.WriteSpeedDifference.ToString("F1", CultureInfo.InvariantCulture),
                comparison.SpeedAdvantagePercent),
            context.L("Tui.Comparison.Performance.ReadDifference",
                comparison.ReadSpeedDifference.ToString("F1", CultureInfo.InvariantCulture)),
            context.L("Tui.Comparison.Performance.Reliable", comparison.MoreReliableDisk),
            context.L("Tui.Comparison.Performance.Recommended", comparison.RecommendedDisk),
        };
        if (!string.IsNullOrWhiteSpace(comparison.Summary))
            lines.Add(comparison.Summary);
        return lines;
    }
}

/// <summary>
/// Native two-disk comparison workspace using the shared IDiskComparisonService for
/// ranking and performance. Multi-disk (2–5) selection and the classic performance view
/// remain available through the classic Comparison handoff.
/// </summary>
public static class TuiGuiComparison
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
            Title = context.L("Nav.Comparison"),
            X = 0, Y = 0, Width = Dim.Fill(), Height = Dim.Fill()
        };
        window.SetScheme(TuiGuiTheme.ToTerminalScheme(colors));

        var filterField = new TextField
        {
            Title = context.L("Tui.Comparison.Filter"),
            X = 1, Y = 0, Width = Dim.Fill(2), Height = 1
        };
        var list = new ListView
        {
            X = 0, Y = 1, Width = Dim.Fill(), Height = Dim.Percent(35),
            CanFocus = true
        };
        var selectionLabel = new Label
        {
            X = 1, Y = Pos.Bottom(list), Width = Dim.Fill(2), Height = 2
        };
        var resultLabel = new Label
        {
            X = 1, Y = Pos.Bottom(selectionLabel), Width = Dim.Fill(2), Height = Dim.Fill(12)
        };
        window.Add(filterField, list, selectionLabel, resultLabel);

        var actions = new FrameView
        {
            X = 0, Y = Pos.AnchorEnd(7), Width = Dim.Fill(), Height = 7
        };
        var actionsBody = TuiGuiLayout.CreateBody(actions);
        var firstButton = new Button
        {
            X = 1, Y = 0, Text = context.L("Tui.Comparison.SetDisk1")
        };
        var secondButton = new Button
        {
            X = Pos.Right(firstButton) + 1, Y = 0, Text = context.L("Tui.Comparison.SetDisk2")
        };
        var compareButton = new Button
        {
            X = 1, Y = 2, Text = context.L("Tui.Comparison.Action.Compare")
        };
        var refreshButton = new Button
        {
            X = Pos.Right(compareButton) + 1, Y = 2, Text = context.L("Common.Refresh")
        };
        var classicButton = new Button
        {
            X = 1, Y = 4, Text = context.L("Tui.Comparison.Classic")
        };
        var backButton = new Button
        {
            X = Pos.Right(classicButton) + 1, Y = 4, Text = context.L("Tui.Comparison.Back")
        };
        TuiGuiLayout.AddActionButtons(actionsBody, firstButton, secondButton, compareButton, refreshButton, classicButton, backButton);
        window.Add(actions);

        string? nextScreen = null;
        bool disposed = false;
        int loadGeneration = 0;
        bool comparing = false;
        string statusText = string.Empty;
        IReadOnlyList<TuiComparisonCard> allCards = Array.Empty<TuiComparisonCard>();
        IReadOnlyList<TuiComparisonCard> filteredCards = Array.Empty<TuiComparisonCard>();
        TuiComparisonCard? firstCard = null;
        TuiComparisonCard? secondCard = null;

        void UpdateSelectionLabel()
        {
            var na = context.L("Tui.Comparison.NoneSelected");
            selectionLabel.Text =
                context.L("Tui.Comparison.Disk1Selected", firstCard?.Model ?? na) + Environment.NewLine +
                context.L("Tui.Comparison.Disk2Selected", secondCard?.Model ?? na);
        }

        void UpdateButtons()
        {
            bool hasSelection = (list.SelectedItem ?? -1) >= 0;
            firstButton.Enabled = !comparing && hasSelection;
            secondButton.Enabled = !comparing && hasSelection;
            compareButton.Enabled = !comparing && firstCard != null && secondCard != null &&
                                    firstCard.Id != secondCard.Id;
            refreshButton.Enabled = !comparing;
            classicButton.Enabled = !comparing;
            backButton.Enabled = !comparing;
        }

        void UpdateAll()
        {
            UpdateSelectionLabel();
            if (!string.IsNullOrWhiteSpace(statusText))
                resultLabel.Text = statusText;
            UpdateButtons();
            app.LayoutAndDraw();
        }

        void Close()
        {
            disposed = true;
            nextScreen = null;
            app.RequestStop(window);
        }

        TuiComparisonCard? SelectedCard()
        {
            var index = list.SelectedItem ?? -1;
            return index >= 0 && index < filteredCards.Count ? filteredCards[index] : null;
        }

        void ApplyFilter()
        {
            filteredCards = TuiComparisonModel.Filter(allCards, filterField.Text);
            if (filteredCards.Count == 0)
            {
                list.SetSource(new ObservableCollection<string>
                {
                    allCards.Count == 0 ? context.L("Tui.Comparison.Status.NoDisks") : context.L("Tui.Comparison.NoMatch")
                });
                list.SelectedItem = null;
            }
            else
            {
                list.SetSource(new ObservableCollection<string>(filteredCards.Select(card =>
                    TuiComparisonModel.FormatRow(card, TuiThemeManager.SupportsUnicode))));
                list.SelectedItem = 0;
            }
            UpdateAll();
        }

        void LoadCards()
        {
            var generation = ++loadGeneration;
            statusText = context.L("Tui.Comparison.Loading");
            UpdateAll();
            _ = Task.Run(async () =>
            {
                try
                {
                    var cards = await context.UseScopedAsync(async services =>
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var repository = services.GetRequiredService<IDiskCardRepository>();
                        var active = await repository.GetActiveAsync().ConfigureAwait(false);
                        return active
                            .Where(card => card.TestCount > 0)
                            .OrderByDescending(card => card.OverallScore)
                            .ThenBy(card => card.ModelName, StringComparer.OrdinalIgnoreCase)
                            .Select(TuiComparisonModel.FromCard)
                            .ToArray();
                    }).ConfigureAwait(false);

                    app.Invoke(() =>
                    {
                        if (disposed || generation != loadGeneration) return;
                        allCards = cards;
                        statusText = cards.Length == 0 ? context.L("Tui.Comparison.Status.NoDisks") : string.Empty;
                        ApplyFilter();
                    });
                }
                catch (OperationCanceledException)
                {
                    // Closing the screen cancels loading.
                }
                catch (Exception ex)
                {
                    app.Invoke(() =>
                    {
                        if (disposed || generation != loadGeneration) return;
                        allCards = Array.Empty<TuiComparisonCard>();
                        filteredCards = allCards;
                        list.SetSource(new ObservableCollection<string>());
                        list.SelectedItem = null;
                        statusText = context.L("Tui.Comparison.LoadFailed", ex.Message);
                        UpdateAll();
                    });
                }
            }, CancellationToken.None);
        }

        void Compare()
        {
            if (comparing || firstCard == null || secondCard == null || firstCard.Id == secondCard.Id)
                return;
            var first = firstCard;
            var second = secondCard;
            var generation = ++loadGeneration;
            comparing = true;
            statusText = context.L("Comparison.Running");
            UpdateAll();
            _ = Task.Run(async () =>
            {
                try
                {
                    var (results, performance) = await context.UseScopedAsync(async services =>
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var comparison = services.GetRequiredService<IDiskComparisonService>();
                        var ranked = await comparison.CompareAsync(new List<int> { first.Id, second.Id })
                            .ConfigureAwait(false);
                        var perf = await comparison.ComparePerformanceAsync(first.Id, second.Id)
                            .ConfigureAwait(false);
                        return (ranked, perf);
                    }).ConfigureAwait(false);

                    app.Invoke(() =>
                    {
                        if (disposed || generation != loadGeneration) return;
                        comparing = false;
                        var lines = new List<string>();
                        lines.AddRange(TuiComparisonModel.FormatResults(results, context));
                        if (lines.Count > 0) lines.Add(string.Empty);
                        lines.AddRange(TuiComparisonModel.FormatPerformance(performance, context));
                        resultLabel.Text = string.Join(Environment.NewLine, lines);
                        statusText = context.L("Comparison.Completed");
                        UpdateSelectionLabel();
                        UpdateButtons();
                        app.LayoutAndDraw();
                    });
                }
                catch (OperationCanceledException)
                {
                    app.Invoke(() =>
                    {
                        if (disposed || generation != loadGeneration) return;
                        comparing = false;
                        statusText = context.L("Tui.Comparison.Cancelled");
                        UpdateAll();
                    });
                }
                catch (Exception ex)
                {
                    app.Invoke(() =>
                    {
                        if (disposed || generation != loadGeneration) return;
                        comparing = false;
                        statusText = context.L("Tui.Comparison.Failed", ex.Message);
                        UpdateAll();
                    });
                }
            }, CancellationToken.None);
        }

        firstButton.Accepted += (_, _) =>
        {
            var selected = SelectedCard();
            if (selected == null) return;
            if (secondCard?.Id == selected.Id)
            {
                statusText = context.L("Tui.Comparison.NeedTwoDistinct");
                UpdateAll();
                return;
            }
            firstCard = selected;
            statusText = string.Empty;
            UpdateAll();
        };
        secondButton.Accepted += (_, _) =>
        {
            var selected = SelectedCard();
            if (selected == null) return;
            if (firstCard?.Id == selected.Id)
            {
                statusText = context.L("Tui.Comparison.NeedTwoDistinct");
                UpdateAll();
                return;
            }
            secondCard = selected;
            statusText = string.Empty;
            UpdateAll();
        };
        compareButton.Accepted += (_, _) => Compare();
        refreshButton.Accepted += (_, _) => LoadCards();
        classicButton.Accepted += (_, _) =>
        {
            if (comparing) return;
            disposed = true;
            nextScreen = ScreenIds.Comparison;
            app.RequestStop(window);
        };
        backButton.Accepted += (_, _) => Close();
        window.KeyDown += (_, key) =>
        {
            if (TuiDashboardShortcuts.Map(key.KeyCode) != TuiDashboardShortcut.Exit) return;
            key.Handled = true;
            if (!comparing) Close();
        };
        filterField.ValueChanged += (_, _) => ApplyFilter();
        list.ValueChanged += (_, _) => UpdateButtons();

        LoadCards();
#pragma warning disable CA2016
        app.Run(window);
#pragma warning restore CA2016
        disposed = true;
        await Task.CompletedTask;
        return nextScreen;
    }
}
