using System.Collections.ObjectModel;
using System.Globalization;
using DiskChecker.Application.Services;
using DiskChecker.Core.Interfaces;
using DiskChecker.Core.Models;
using DiskChecker.Core.Scoring;
using DiskChecker.TUI.Services;
using Microsoft.Extensions.DependencyInjection;
using Terminal.Gui.App;
using Terminal.Gui.Drivers;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace DiskChecker.TUI.App;

/// <summary>Pure content model for the native Terminal.Gui SMART overview.</summary>
public sealed record TuiSmartOverviewData(
    string Header,
    IReadOnlyList<string> SummaryLines,
    IReadOnlyList<string> AttributeRows);

public static class TuiSmartOverviewModel
{
    public static TuiSmartOverviewData Build(
        CoreDriveInfo? disk, SmartaData? smart, TuiContext context, bool unicode = true)
    {
        ArgumentNullException.ThrowIfNull(context);
        var sep = TuiDashboardFormats.Separator(unicode);

        if (disk == null)
        {
            return new TuiSmartOverviewData(
                context.L("Tui.Smart.Overview.NoDisk"),
                Array.Empty<string>(),
                Array.Empty<string>());
        }

        var name = !string.IsNullOrWhiteSpace(disk.Name)
            ? disk.Name
            : !string.IsNullOrWhiteSpace(disk.Model) ? disk.Model : "?";
        var path = string.IsNullOrWhiteSpace(disk.Path) ? "?" : disk.Path;
        var header = name + sep + path;

        if (smart == null)
        {
            return new TuiSmartOverviewData(
                header,
                new[] { context.L("Tui.Dashboard.Detail.SmartDataUnavailable") },
                new[] { context.L("Tui.Smart.Overview.NoAttributes") });
        }

        var summary = new List<string>();
        if (smart.IsDiagnosticInvalid)
            summary.Add(context.L("Tui.Smart.Overview.InvalidDiagnostics"));

        var health = SafeDestructiveScoring.EvaluateHealth(smart) switch
        {
            SafeDestructiveHealth.Warning => context.L("Tui.Dashboard.Health.Warning"),
            SafeDestructiveHealth.Critical => context.L("Tui.Dashboard.Health.Critical"),
            _ => context.L("Tui.Dashboard.Health.Healthy")
        };
        var powerOn = smart.PowerOnHours.HasValue
            ? smart.PowerOnHours.Value.ToString(CultureInfo.InvariantCulture)
            : "N/A";
        summary.Add(string.Join(sep,
            context.L("Tui.Dashboard.Detail.Temperature", TuiFormats.Temperature(smart.Temperature)),
            context.L("Tui.Dashboard.Detail.Health", health),
            context.L("Tui.Dashboard.Detail.PowerOn", powerOn)));
        summary.Add(context.L("Tui.Dashboard.Detail.Serial",
            string.IsNullOrWhiteSpace(smart.SerialNumber) ? "N/A" : smart.SerialNumber));
        if (!string.IsNullOrWhiteSpace(smart.FailurePrediction))
            summary.Add(context.L("Tui.Smart.Overview.Prediction", smart.FailurePrediction));

        var rows = smart.Attributes
            .OrderBy(a => a.Id)
            .Select(a =>
            {
                var nameCell = TuiFormats.Ellipsis(a.Name, 24);
                var status = a.IsOk ? "OK" : "FAIL";
                var failed = string.IsNullOrWhiteSpace(a.WhenFailed) ? string.Empty : " " + a.WhenFailed;
                return string.Format(CultureInfo.InvariantCulture,
                    "{0,3}  {1,-24} {2,3} {3,3} {4,3} {5,12} {6,-4}{7}",
                    a.Id, nameCell, a.Value, a.Worst, a.Threshold, a.RawValue, status, failed);
            })
            .ToArray();

        if (rows.Length == 0)
            rows = new[] { context.L("Tui.Smart.Overview.NoAttributes") };

        return new TuiSmartOverviewData(header, summary, rows);
    }
}

/// <summary>
/// Native read-only SMART overview for the disk selected in the dashboard. Slow SMART
/// loading runs off the UI loop with a generation guard; detailed actions/certificates
/// stay available through the classic SMART screen handoff.
/// </summary>
public static class TuiGuiSmartOverview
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
            Title = context.L("SMART.Title"),
            X = 0, Y = 0, Width = Dim.Fill(), Height = Dim.Fill()
        };
        window.SetScheme(TuiGuiTheme.ToTerminalScheme(colors));

        var header = new Label
        {
            X = 1, Y = 0, Width = Dim.Fill(1), Height = 1
        };
        var summary = new Label
        {
            X = 1, Y = 1, Width = Dim.Fill(1), Height = 5
        };
        var attributes = new ListView
        {
            X = 0, Y = 0, Width = Dim.Fill(), Height = Dim.Fill(),
            CanFocus = true
        };
        var attributesFrame = new FrameView
        {
            Title = context.L("Tui.Smart.Overview.Attributes"),
            X = 0, Y = Pos.Bottom(summary), Width = Dim.Fill(), Height = Dim.Fill(5),
            CanFocus = true
        };
        var attributesBody = TuiGuiLayout.CreateBody(attributesFrame);
        attributesBody.Add(attributes);
        window.Add(header, summary, attributesFrame);

        var actions = new FrameView
        {
            X = 0, Y = Pos.AnchorEnd(4), Width = Dim.Fill(), Height = 4
        };
        var actionsBody = TuiGuiLayout.CreateBody(actions);
        var refreshButton = new Button
        {
            Text = context.L("Tui.Smart.Overview.Refresh"),
            X = 1, Y = 0
        };
        var certificateButton = new Button
        {
            Text = context.L("Tui.Smart.Overview.Certificate"),
            X = Pos.Right(refreshButton) + 1, Y = 0,
            Enabled = false
        };
        var classicButton = new Button
        {
            Text = context.L("Tui.Smart.Overview.MoreActions"),
            X = 1, Y = 1
        };
        var closeButton = new Button
        {
            Text = context.L("Tui.Smart.Overview.Close"),
            X = Pos.Right(classicButton) + 1, Y = 1
        };
        TuiGuiLayout.AddActionButtons(actionsBody, refreshButton, certificateButton, classicButton, closeButton);
        window.Add(actions);

        string? nextScreen = null;
        int loadGeneration = 0;
        CancellationTokenSource? loadCts = null;
        SmartaData? currentSmart = null;

        void Close()
        {
            nextScreen = null;
            app.RequestStop(window);
        }
        refreshButton.Accepted += (_, _) => LoadSmart();
        certificateButton.Accepted += async (_, _) =>
        {
            var disk = context.Selection.SelectedDisk;
            if (disk == null || currentSmart == null)
            {
                TuiGuiDialogs.Warning(app, context, context.L("SMART.Title"),
                    context.L("Tui.Smart.Overview.CertificateNeedsData"));
                return;
            }
            try
            {
                using var scope = context.CreateScope();
                var smartCheck = scope.ServiceProvider.GetRequiredService<SmartCheckService>();
                var result = await smartCheck.RunAsync(disk, CancellationToken.None).ConfigureAwait(false);
                if (result?.SmartaData == null || result.Rating == null)
                {
                    TuiGuiDialogs.Warning(app, context, context.L("SMART.Title"),
                        context.L("Tui.Smart.Overview.CertificateNeedsData"));
                    return;
                }
                var cardService = scope.ServiceProvider.GetRequiredService<DiskCardTestService>();
                var card = await cardService.GetOrCreateCardAsync(disk, result.SmartaData, CancellationToken.None).ConfigureAwait(false);
                var session = await cardService.SaveSmartCheckAsync(
                    card, result.SmartaData, result.Rating, TestType.SmartShort,
                    DiskChecker.TUI.Screens.SmartCheckScreen.BuildSmartCertificateNotes(result.SmartaData),
                    CancellationToken.None).ConfigureAwait(false);
                context.Selection.SelectedDiskCardId = card.Id;
                context.Selection.SelectedTestSessionId = session.Id;
                context.Selection.SelectedCertificateId = null;
                nextScreen = Screens.ScreenIds.Certificate;
                app.RequestStop(window);
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException
                                       or Microsoft.EntityFrameworkCore.DbUpdateException)
            {
                TuiGuiDialogs.Error(app, context, context.L("SMART.Title"),
                    context.L("Tui.Smart.Overview.CertificateFailed", ex.Message));
            }
        };
        classicButton.Accepted += (_, _) =>
        {
            nextScreen = Screens.ScreenIds.SmartCheck;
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

        void Apply(TuiSmartOverviewData data, SmartaData? smart)
        {
            currentSmart = smart;
            certificateButton.Enabled = smart != null;
            header.Text = data.Header;
            summary.Text = string.Join(Environment.NewLine, data.SummaryLines);
            attributes.SetSource(new ObservableCollection<string>(data.AttributeRows));
            attributes.SelectedItem = 0;
            app.LayoutAndDraw();
        }

        void LoadSmart()
        {
            var disk = context.Selection.SelectedDisk;
            if (disk == null)
            {
                Apply(TuiSmartOverviewModel.Build(null, null, context,
                    TuiThemeManager.SupportsUnicode), null);
                return;
            }

            var generation = ++loadGeneration;
            loadCts?.Cancel();
            loadCts = null;
            var loading = TuiSmartOverviewModel.Build(disk, null, context,
                TuiThemeManager.SupportsUnicode) with
            {
                SummaryLines = new[] { context.L("Tui.Smart.Overview.Loading") }
            };
            Apply(loading, null);

            if (!disk.SupportsSmart ||
                context.GetService<ISmartaProvider>() is not { } provider)
            {
                Apply(TuiSmartOverviewModel.Build(disk, null, context,
                    TuiThemeManager.SupportsUnicode), null);
                return;
            }

            var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            loadCts = cts;
            _ = Task.Run(async () =>
            {
                try
                {
                    var smart = await provider.GetSmartaDataAsync(disk.Path, cts.Token)
                        .ConfigureAwait(false);
                    app.Invoke(() =>
                    {
                        if (generation != loadGeneration) return;
                        Apply(TuiSmartOverviewModel.Build(disk, smart, context,
                            TuiThemeManager.SupportsUnicode), smart);
                    });
                }
                catch (OperationCanceledException)
                {
                    // Timed out or closed: the explicit unavailable state stays visible.
                }
                catch (Exception)
                {
                    // Provider failure: Build(disk, null) already shows unavailable.
                }
            }, cts.Token);
        }

        LoadSmart();
        // Terminal.Gui 2.2.2 Run(IRunnable) has no CancellationToken overload; shutdown is
        // driven by the close/Esc handlers and the caller's cancellation check.
#pragma warning disable CA2016
        app.Run(window);
#pragma warning restore CA2016
        await Task.CompletedTask;
        return nextScreen;
    }
}
