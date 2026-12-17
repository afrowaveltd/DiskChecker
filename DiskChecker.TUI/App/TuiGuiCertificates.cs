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

/// <summary>One persisted disk certificate shown by the native certificate browser.</summary>
public sealed record TuiCertificateEntry(
    int Id,
    int DiskCardId,
    string Number,
    string Model,
    string Serial,
    string Grade,
    double Score,
    string TestType,
    DateTime GeneratedAt,
    string GeneratedText,
    bool Recommended,
    string Capacity,
    string Interface,
    TimeSpan TestDuration,
    int ErrorCount,
    string? RecommendationNotes);

/// <summary>Pure filtering/formatting for the native certificate browser.</summary>
public static class TuiCertificatesModel
{
    public static IReadOnlyList<TuiCertificateEntry> Filter(
        IReadOnlyList<TuiCertificateEntry> entries, string? query)
    {
        if (entries == null || entries.Count == 0) return Array.Empty<TuiCertificateEntry>();
        if (string.IsNullOrWhiteSpace(query)) return entries;
        var needle = query.Trim();
        return entries.Where(entry =>
                entry.Model.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
                entry.Serial.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
                entry.Number.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
                entry.Grade.Contains(needle, StringComparison.OrdinalIgnoreCase))
            .ToArray();
    }

    public static string FormatRow(TuiCertificateEntry entry, bool unicode = true)
    {
        var sep = TuiDashboardFormats.Separator(unicode);
        return string.Join(sep,
            TuiFormats.Ellipsis(entry.Number, 24),
            TuiFormats.Ellipsis(entry.Model, 22),
            TuiFormats.Ellipsis(entry.Serial, 16),
            entry.Grade,
            entry.Score.ToString("F0", CultureInfo.InvariantCulture),
            entry.TestType,
            entry.GeneratedText);
    }

    public static IReadOnlyList<string> FormatDetail(TuiCertificateEntry entry, TuiContext context)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(context);
        var na = context.L("Report.Label.NA");
        var yes = context.L("Tui.Certificates.Detail.Yes");
        var no = context.L("Tui.Certificates.Detail.No");
        var lines = new List<string>
        {
            context.L("Tui.Certificates.Detail.Number", entry.Number),
            context.L("Tui.Certificates.Detail.Disk", entry.Model, entry.Serial,
                string.IsNullOrWhiteSpace(entry.Capacity) ? na : entry.Capacity),
            context.L("Tui.Certificates.Detail.Test", entry.TestType, entry.Grade,
                entry.Score.ToString("F0", CultureInfo.InvariantCulture)),
            context.L("Tui.Certificates.Detail.Generated", entry.GeneratedText),
            context.L("Tui.Certificates.Detail.DurationErrors",
                TuiFormats.Duration(entry.TestDuration),
                entry.ErrorCount.ToString(CultureInfo.InvariantCulture)),
            context.L("Tui.Certificates.Detail.Recommended", entry.Recommended ? yes : no),
        };
        if (!string.IsNullOrWhiteSpace(entry.RecommendationNotes))
            lines.Add(context.L("Tui.Certificates.Detail.Notes", entry.RecommendationNotes!));
        return lines;
    }
}

/// <summary>
/// Native read-only certificate browser loading real cards/certificates from the
/// database. PDF export, technician assessment and opening the disk card stay available
/// through the classic certificate browser handoff.
/// </summary>
public static class TuiGuiCertificates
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
            Title = context.L("Nav.Certificates"),
            X = 0, Y = 0, Width = Dim.Fill(), Height = Dim.Fill()
        };
        window.SetScheme(TuiGuiTheme.ToTerminalScheme(colors));

        var filterField = new TextField
        {
            Title = context.L("Tui.Certificates.Filter"),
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
            Text = context.L("Tui.Certificates.Classic")
        };
        var closeButton = new Button
        {
            X = Pos.Right(classicButton) + 1, Y = 0,
            Text = context.L("Tui.Certificates.Back"),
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
            nextScreen = ScreenIds.Certificates;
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

        IReadOnlyList<TuiCertificateEntry> allEntries = Array.Empty<TuiCertificateEntry>();
        IReadOnlyList<TuiCertificateEntry> filteredEntries = Array.Empty<TuiCertificateEntry>();
        int loadGeneration = 0;

        void UpdateDetail()
        {
            var index = list.SelectedItem ?? -1;
            if (index < 0 || index >= filteredEntries.Count)
            {
                detail.Text = context.L("Tui.Certificates.NoMatch");
                app.LayoutAndDraw();
                return;
            }
            detail.Text = string.Join(Environment.NewLine,
                TuiCertificatesModel.FormatDetail(filteredEntries[index], context));
            app.LayoutAndDraw();
        }

        void ApplyFilter()
        {
            filteredEntries = TuiCertificatesModel.Filter(allEntries, filterField.Text);
            if (filteredEntries.Count == 0)
            {
                list.SetSource(new ObservableCollection<string>
                {
                    allEntries.Count == 0
                        ? context.L("CertificateBrowser.NoCertificates")
                        : context.L("Tui.Certificates.NoMatch")
                });
                list.SelectedItem = null;
            }
            else
            {
                list.SetSource(new ObservableCollection<string>(filteredEntries.Select(entry =>
                    TuiCertificatesModel.FormatRow(entry, TuiThemeManager.SupportsUnicode))));
                list.SelectedItem = 0;
            }
            UpdateDetail();
        }

        void LoadRows()
        {
            var generation = ++loadGeneration;
            detail.Text = context.L("Tui.Certificates.Loading");
            app.LayoutAndDraw();
            _ = Task.Run(async () =>
            {
                try
                {
                    var rows = await context.UseScopedAsync(async services =>
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var repository = services.GetRequiredService<IDiskCardRepository>();
                        var result = new List<TuiCertificateEntry>();
                        var cards = await repository.GetAllAsync().ConfigureAwait(false);
                        foreach (var card in cards)
                        {
                            var certificates = await repository.GetCertificatesAsync(card.Id)
                                .ConfigureAwait(false);
                            foreach (var certificate in certificates)
                            {
                                result.Add(new TuiCertificateEntry(
                                    certificate.Id,
                                    certificate.DiskCardId,
                                    certificate.CertificateNumber,
                                    certificate.DiskModel,
                                    certificate.SerialNumber,
                                    certificate.Grade,
                                    certificate.Score,
                                    certificate.TestType,
                                    certificate.GeneratedAt,
                                    certificate.GeneratedAt.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture),
                                    certificate.Recommended,
                                    certificate.Capacity,
                                    certificate.Interface,
                                    certificate.TestDuration,
                                    certificate.ErrorCount,
                                    certificate.RecommendationNotes));
                            }
                        }
                        return result.OrderByDescending(row => row.GeneratedAt).ToArray();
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
                        allEntries = Array.Empty<TuiCertificateEntry>();
                        filteredEntries = allEntries;
                        list.SetSource(new ObservableCollection<string>());
                        list.SelectedItem = null;
                        detail.Text = context.L("Tui.Certificates.LoadFailed", ex.Message);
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
