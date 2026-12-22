using System.Collections.ObjectModel;
using System.Globalization;
using DiskChecker.Application.Services;
using DiskChecker.Core.Interfaces;
using DiskChecker.Core.Models;
using DiskChecker.Core.Scoring;
using DiskChecker.Core.Services;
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

    /// <summary>
    /// Formats the real persisted SMART trend history summary. Missing history and loading
    /// are explicit states; no degradation claim is made without stored snapshots/trends.
    /// </summary>
    public static IReadOnlyList<string> FormatTrends(
        SmartTrendReport? report, bool cardFound, bool loading, TuiContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (loading)
            return new[] { context.L("Tui.Smart.Overview.TrendsLoading") };
        if (!cardFound || report == null || report.SnapshotCount <= 0)
            return new[] { context.L("Analysis.Smart.NoTrends") };

        var lines = new List<string>
        {
            context.L("Tui.Smart.Overview.TrendsTitle") + ": " +
            context.L("Tui.Smart.Overview.TrendsSummary",
                report.SnapshotCount.ToString(CultureInfo.InvariantCulture),
                FormatTrendDate(report.FirstSnapshot),
                FormatTrendDate(report.LastSnapshot))
        };
        if (report.SnapshotCount < 2)
        {
            lines.Add(context.L("Tui.Smart.Overview.TrendsNeedMore"));
            return lines;
        }

        int degrading = report.Trends.Count(trend => trend.IsDegrading);
        int critical = report.Trends.Count(trend => trend.IsDegrading &&
            trend.DaysUntilCritical.HasValue && trend.DaysUntilCritical.Value < 90);
        lines.Add(degrading > 0
            ? context.L("Tui.Smart.Overview.TrendsDegrading",
                degrading.ToString(CultureInfo.InvariantCulture),
                critical.ToString(CultureInfo.InvariantCulture))
            : context.L("Tui.Smart.Overview.TrendsStable"));
        return lines;
    }

    private static string FormatTrendDate(DateTime? value) =>
        value.HasValue
            ? value.Value.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : "N/A";

    /// <summary>Maps a SMART self-test status to its localized description.</summary>
    public static string DescribeSelfTestStatus(SmartaSelfTestStatus? status, TuiContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return status switch
        {
            null => context.L("Tui.Smart.Overview.SelfTest.Unavailable"),
            SmartaSelfTestStatus.NoTest => context.L("Tui.Smart.Overview.SelfTest.Status.None"),
            SmartaSelfTestStatus.InProgress => context.L("Tui.Smart.Overview.SelfTest.Status.InProgress"),
            SmartaSelfTestStatus.CompletedWithoutError => context.L("Tui.Smart.Overview.SelfTest.Status.Completed"),
            SmartaSelfTestStatus.AbortedByUser or SmartaSelfTestStatus.AbortedByHost =>
                context.L("Tui.Smart.Overview.SelfTest.Status.Aborted"),
            SmartaSelfTestStatus.Unknown or SmartaSelfTestStatus.FatalError =>
                context.L("Tui.Smart.Overview.SelfTest.Status.Failed"),
            _ => context.L("Tui.Smart.Overview.SelfTest.Status.CompletedError")
        };
    }

    /// <summary>Formats the latest stored SMART self-test entry or an explicit missing state.</summary>
    public static string DescribeSelfTest(SmartaData? smart, TuiContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (smart == null)
            return context.L("Tui.Smart.Overview.SelfTest.Unavailable");
        var latest = smart.SelfTests.FirstOrDefault();
        if (latest == null)
            return context.L("Tui.Smart.Overview.SelfTest.NoRecord");
        string type = latest.Type switch
        {
            SmartaSelfTestType.ShortTest or SmartaSelfTestType.Quick =>
                context.L("Tui.Smart.Overview.SelfTest.Type.Short"),
            SmartaSelfTestType.Extended or SmartaSelfTestType.LongTest =>
                context.L("Tui.Smart.Overview.SelfTest.Type.Extended"),
            SmartaSelfTestType.Abort => context.L("Tui.Smart.Overview.SelfTest.Type.Abort"),
            _ => context.L("Tui.Smart.Overview.SelfTest.Type.Other")
        };
        return context.L("Tui.Smart.Overview.SelfTest.Last", type,
            DescribeSelfTestStatus(latest.Status, context));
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
        var trends = new Label
        {
            X = 1, Y = Pos.Bottom(summary), Width = Dim.Fill(1), Height = 3
        };
        var attributes = new ListView
        {
            X = 0, Y = 0, Width = Dim.Fill(), Height = Dim.Fill(),
            CanFocus = true
        };
        var attributesFrame = new FrameView
        {
            Title = context.L("Tui.Smart.Overview.Attributes"),
            X = 0, Y = Pos.Bottom(trends), Width = Dim.Fill(), Height = Dim.Fill(15),
            CanFocus = true
        };
        var attributesBody = TuiGuiLayout.CreateBody(attributesFrame);
        attributesBody.Add(attributes);
        window.Add(header, summary, trends, attributesFrame);

        var actions = new FrameView
        {
            X = 0, Y = Pos.AnchorEnd(6), Width = Dim.Fill(), Height = 6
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
        var shortSelfTestButton = new Button
        {
            Text = context.L("Tui.Smart.Overview.SelfTest.Short"),
            X = 1, Y = 1
        };
        var extendedSelfTestButton = new Button
        {
            Text = context.L("Tui.Smart.Overview.SelfTest.Extended"),
            X = Pos.Right(shortSelfTestButton) + 1, Y = 1
        };
        var abortSelfTestButton = new Button
        {
            Text = context.L("Tui.Smart.Overview.SelfTest.Abort"),
            X = Pos.Right(extendedSelfTestButton) + 1, Y = 1
        };
        var classicButton = new Button
        {
            Text = context.L("Tui.Smart.Overview.MoreActions"),
            X = 1, Y = 2
        };
        var closeButton = new Button
        {
            Text = context.L("Tui.Smart.Overview.Close"),
            X = Pos.Right(classicButton) + 1, Y = 2
        };
        TuiGuiLayout.AddActionButtons(actionsBody, refreshButton, certificateButton,
            shortSelfTestButton, extendedSelfTestButton, abortSelfTestButton, classicButton, closeButton);
        var selfTestStatusLabel = new Label
        {
            X = 1, Y = 3, Width = Dim.Fill(2), Height = 1
        };
        actionsBody.Add(selfTestStatusLabel);
        window.Add(actions);

        string? nextScreen = null;
        bool disposed = false;
        int loadGeneration = 0;
        CancellationTokenSource? loadCts = null;
        SmartaData? currentSmart = null;
        bool selfTestBusy = false;
        bool selfTestRunning = false;
        bool selfTestPollInFlight = false;
        object? selfTestTimerToken = null;

        void StopPollingSelfTest()
        {
            selfTestRunning = false;
            if (selfTestTimerToken != null)
            {
                app.RemoveTimeout(selfTestTimerToken);
                selfTestTimerToken = null;
            }
        }

        void StopForNavigation(string? target)
        {
            disposed = true;
            loadCts?.Cancel();
            StopPollingSelfTest();
            nextScreen = target;
            app.RequestStop(window);
        }

        void UpdateSelfTestControls()
        {
            bool hasSmart = currentSmart != null;
            bool idle = !selfTestBusy && !selfTestRunning;
            shortSelfTestButton.Enabled = hasSmart && idle;
            extendedSelfTestButton.Enabled = hasSmart && idle;
            abortSelfTestButton.Enabled = hasSmart && !selfTestBusy;
            refreshButton.Enabled = !selfTestBusy && !selfTestRunning;
            certificateButton.Enabled = hasSmart && idle;
        }

        void Close() => StopForNavigation(null);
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
                StopForNavigation(Screens.ScreenIds.Certificate);
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException
                                       or Microsoft.EntityFrameworkCore.DbUpdateException)
            {
                TuiGuiDialogs.Error(app, context, context.L("SMART.Title"),
                    context.L("Tui.Smart.Overview.CertificateFailed", ex.Message));
            }
        };
        classicButton.Accepted += (_, _) => StopForNavigation(Screens.ScreenIds.SmartCheck);
        closeButton.Accepted += (_, _) => Close();
        shortSelfTestButton.Accepted += async (_, _) =>
        {
            await StartSelfTestAsync(SmartaSelfTestType.ShortTest);
        };
        extendedSelfTestButton.Accepted += async (_, _) =>
        {
            await StartSelfTestAsync(SmartaSelfTestType.Extended);
        };
        abortSelfTestButton.Accepted += async (_, _) =>
        {
            await AbortSelfTestAsync();
        };
        window.KeyDown += (_, key) =>
        {
            if (TuiDashboardShortcuts.Map(key.KeyCode) == TuiDashboardShortcut.Exit)
            {
                key.Handled = true;
                Close();
            }
        };

        void Apply(TuiSmartOverviewData data, SmartaData? smart, IReadOnlyList<string> trendLines)
        {
            currentSmart = smart;
            header.Text = data.Header;
            summary.Text = string.Join(Environment.NewLine, data.SummaryLines);
            trends.Text = string.Join(Environment.NewLine, trendLines);
            if (!selfTestRunning)
                selfTestStatusLabel.Text = TuiSmartOverviewModel.DescribeSelfTest(smart, context);
            UpdateSelfTestControls();
            attributes.SetSource(new ObservableCollection<string>(data.AttributeRows));
            attributes.SelectedItem = 0;
            app.LayoutAndDraw();
        }

        async Task StartSelfTestAsync(SmartaSelfTestType type)
        {
            var disk = context.Selection.SelectedDisk;
            if (disk == null || currentSmart == null || selfTestBusy || selfTestRunning)
                return;
            if (disk.IsSystemDisk)
            {
                TuiGuiDialogs.Error(app, context, context.L("Tui.Smart.Overview.SelfTest.Title"),
                    context.L("Tui.Smart.Overview.SelfTest.SystemDisk"));
                return;
            }

            string typeLabel = type == SmartaSelfTestType.ShortTest
                ? context.L("Tui.Smart.Overview.SelfTest.Short")
                : context.L("Tui.Smart.Overview.SelfTest.Extended");
            if (!TuiGuiDialogs.Confirm(app, context, context.L("Tui.Smart.Overview.SelfTest.Title"),
                    context.L("Tui.Smart.Overview.SelfTest.Confirm", typeLabel, disk.Name, disk.Path)))
                return;

            selfTestBusy = true;
            UpdateSelfTestControls();
            app.LayoutAndDraw();
            bool started = false;
            string? error = null;
            try
            {
                started = await context.UseScopedAsync(services =>
                    services.GetRequiredService<SmartCheckService>()
                        .StartSelfTestAsync(disk, type, CancellationToken.None));
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException)
            {
                error = ex.Message;
            }
            selfTestBusy = false;
            app.Invoke(() =>
            {
                if (disposed) return;
                if (!started)
                {
                    UpdateSelfTestControls();
                    app.LayoutAndDraw();
                    string message = context.L("Tui.Smart.Overview.SelfTest.StartFailed");
                    if (!string.IsNullOrWhiteSpace(error))
                        message += " " + error;
                    TuiGuiDialogs.Error(app, context, context.L("Tui.Smart.Overview.SelfTest.Title"), message);
                    return;
                }

                selfTestRunning = true;
                selfTestStatusLabel.Text = context.L("Tui.Smart.Overview.SelfTest.Started", typeLabel);
                UpdateSelfTestControls();
                app.LayoutAndDraw();
                selfTestTimerToken = app.AddTimeout(TimeSpan.FromSeconds(3), () =>
                {
                    if (disposed || !selfTestRunning) return false;
                    _ = PollSelfTestOnceAsync(disk, typeLabel);
                    return true;
                });
                _ = PollSelfTestOnceAsync(disk, typeLabel);
            });
        }

        async Task PollSelfTestOnceAsync(CoreDriveInfo disk, string typeLabel)
        {
            if (selfTestPollInFlight) return;
            selfTestPollInFlight = true;
            SmartaSelfTestStatus? status = null;
            try
            {
                status = await context.UseScopedAsync(services =>
                    services.GetRequiredService<SmartCheckService>()
                        .GetSelfTestStatusAsync(disk, CancellationToken.None));
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException)
            {
                status = null;
            }
            finally
            {
                selfTestPollInFlight = false;
            }

            if (disposed || !selfTestRunning) return;
            string statusText = TuiSmartOverviewModel.DescribeSelfTestStatus(status, context);
            app.Invoke(() =>
            {
                if (disposed || !selfTestRunning) return;
                selfTestStatusLabel.Text = context.L("Tui.Smart.Overview.SelfTest.Running", typeLabel, statusText);
                if (!status.HasValue)
                {
                    StopPollingSelfTest();
                    UpdateSelfTestControls();
                    app.LayoutAndDraw();
                    return;
                }
                if (status.Value != SmartaSelfTestStatus.InProgress)
                {
                    StopPollingSelfTest();
                    UpdateSelfTestControls();
                    LoadSmart(fresh: true);
                    return;
                }
                app.LayoutAndDraw();
            });
        }

        async Task AbortSelfTestAsync()
        {
            var disk = context.Selection.SelectedDisk;
            if (disk == null || currentSmart == null || selfTestBusy)
                return;
            if (!TuiGuiDialogs.Confirm(app, context, context.L("Tui.Smart.Overview.SelfTest.Title"),
                    context.L("Tui.Smart.Overview.SelfTest.AbortConfirm")))
                return;

            selfTestBusy = true;
            UpdateSelfTestControls();
            app.LayoutAndDraw();
            bool aborted = false;
            try
            {
                aborted = await context.UseScopedAsync(services =>
                    services.GetRequiredService<SmartCheckService>()
                        .StartSelfTestAsync(disk, SmartaSelfTestType.Abort, CancellationToken.None));
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException)
            {
                aborted = false;
            }
            selfTestBusy = false;
            app.Invoke(() =>
            {
                if (disposed) return;
                if (aborted)
                    StopPollingSelfTest();
                UpdateSelfTestControls();
                app.LayoutAndDraw();
                if (aborted)
                {
                    TuiGuiDialogs.Info(app, context, context.L("Tui.Smart.Overview.SelfTest.Title"),
                        context.L("Tui.Smart.Overview.SelfTest.Aborted"));
                    LoadSmart(fresh: true);
                }
                else
                {
                    TuiGuiDialogs.Error(app, context, context.L("Tui.Smart.Overview.SelfTest.Title"),
                        context.L("Tui.Smart.Overview.SelfTest.AbortFailed"));
                }
            });
        }

        void LoadSmart(bool fresh = false)
        {
            var disk = context.Selection.SelectedDisk;
            if (disk == null)
            {
                Apply(TuiSmartOverviewModel.Build(null, null, context,
                        TuiThemeManager.SupportsUnicode), null,
                    TuiSmartOverviewModel.FormatTrends(null, false, false, context));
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
            Apply(loading, null, TuiSmartOverviewModel.FormatTrends(null, false, true, context));

            if (!disk.SupportsSmart ||
                context.GetService<ISmartaProvider>() is not { } provider)
            {
                Apply(TuiSmartOverviewModel.Build(disk, null, context,
                        TuiThemeManager.SupportsUnicode), null,
                    TuiSmartOverviewModel.FormatTrends(null, false, false, context));
                return;
            }

            var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            loadCts = cts;
            _ = Task.Run(async () =>
            {
                SmartaData? smart = null;
                bool cardFound = false;
                SmartTrendReport? report = null;
                try
                {
                    smart = fresh && provider is IAdvancedSmartaProvider advanced
                        ? await advanced.GetFreshSmartaDataAsync(disk.Path, cts.Token)
                            .ConfigureAwait(false)
                        : await provider.GetSmartaDataAsync(disk.Path, cts.Token)
                            .ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    // Timeout, refresh or close: SMART stays explicitly unavailable.
                }
                catch (Exception)
                {
                    // Provider failure: Build(disk, null) shows the unavailable state.
                }

                try
                {
                    await context.UseScopedAsync(async services =>
                    {
                        cts.Token.ThrowIfCancellationRequested();
                        var repository = services.GetRequiredService<IDiskCardRepository>();
                        var card = await TuiDiskCardLookup.FindAsync(repository, disk, smart)
                            .ConfigureAwait(false);
                        if (card != null)
                        {
                            cardFound = true;
                            var trendService = new SmartTrendService(repository);
                            report = await trendService.BuildTrendReportAsync(card.Id, cts.Token)
                                .ConfigureAwait(false);
                        }
                    }).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    // Timeout, refresh or close: trend history stays unavailable.
                }
                catch (Exception ex) when (ex is IOException or InvalidOperationException
                                           or UnauthorizedAccessException
                                           or Microsoft.EntityFrameworkCore.DbUpdateException)
                {
                    cardFound = false;
                    report = null;
                }

                app.Invoke(() =>
                {
                    if (disposed || generation != loadGeneration) return;
                    Apply(TuiSmartOverviewModel.Build(disk, smart, context,
                            TuiThemeManager.SupportsUnicode), smart,
                        TuiSmartOverviewModel.FormatTrends(report, cardFound, false, context));
                });
            }, CancellationToken.None);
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
