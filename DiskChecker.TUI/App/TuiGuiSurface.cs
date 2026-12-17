using System.Globalization;
using DiskChecker.Application.Services;
using DiskChecker.Core.Interfaces;
using DiskChecker.Core.Models;
using DiskChecker.TUI.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Terminal.Gui.App;
using Terminal.Gui.Drivers;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace DiskChecker.TUI.App;

/// <summary>Thread-safe live snapshot written by the surface progress callback.</summary>
public sealed record TuiSurfaceProgressSnapshot(
    double Percent,
    long BytesProcessed,
    double ThroughputMbps,
    TimeSpan? Elapsed,
    string? Phase,
    bool HasSample);

/// <summary>
/// Measurement-side surface progress mailbox. The progress reporter only updates this
/// object (brief lock, no UI dispatch); the Terminal.Gui timer snapshots it for rendering.
/// </summary>
public sealed class TuiSurfaceProgressState
{
    private readonly object _gate = new();
    private TuiSurfaceProgressSnapshot _snapshot = new(0, 0, 0, null, null, false);

    public void Reset()
    {
        lock (_gate) _snapshot = new TuiSurfaceProgressSnapshot(0, 0, 0, null, null, false);
    }

    public void Update(SurfaceTestProgress progress)
    {
        ArgumentNullException.ThrowIfNull(progress);
        lock (_gate)
        {
            _snapshot = new TuiSurfaceProgressSnapshot(
                progress.PercentComplete,
                progress.BytesProcessed,
                progress.CurrentThroughputMbps,
                progress.TotalElapsed,
                progress.Phase,
                true);
        }
    }

    public TuiSurfaceProgressSnapshot Snapshot()
    {
        lock (_gate) return _snapshot;
    }
}

/// <summary>Pure formatting helpers for the native read-only surface screen.</summary>
public static class TuiSurfaceModel
{
    public static string FormatProgress(TuiSurfaceProgressSnapshot progress, TuiContext context)
    {
        ArgumentNullException.ThrowIfNull(progress);
        ArgumentNullException.ThrowIfNull(context);
        if (!progress.HasSample) return context.L("Tui.Surface.Progress.Idle");
        return context.L("Tui.Surface.Progress",
            progress.Percent.ToString("F1", CultureInfo.InvariantCulture),
            TuiFormats.Bytes(progress.BytesProcessed),
            TuiFormats.Speed(progress.ThroughputMbps),
            TuiFormats.Duration(progress.Elapsed ?? TimeSpan.Zero));
    }

    public static IReadOnlyList<string> FormatResult(
        TuiSurfaceTestReport report, SurfacePersistenceOutcome? saved, TuiContext context)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(context);
        var lines = new List<string>();
        if (report.Completed)
        {
            var na = context.L("Report.Label.NA");
            string Speed(double value) => report.Samples.Count == 0 && value == 0
                ? na
                : TuiFormats.Speed(value);

            lines.Add(context.L("Tui.Surface.Result.Line",
                Speed(report.AverageSpeedMbps),
                Speed(report.MinSpeedMbps),
                Speed(report.MaxSpeedMbps),
                report.ErrorCount.ToString(CultureInfo.InvariantCulture),
                TuiFormats.Duration(report.Duration)));
            lines.Add(context.L("Tui.Surface.Result.Data",
                TuiFormats.Bytes(report.ProcessedBytes),
                TuiFormats.Bytes(report.TotalBytes)));
        }
        if (saved != null)
            lines.Add(context.L("Tui.Surface.Saved", saved.SessionId));
        return lines;
    }
}

/// <summary>
/// Native Terminal.Gui surface test limited to non-destructive sequential read scans
/// (full disk or 512 MB quick sample). Write-verify and sanitization deliberately stay
/// in the classic screen where their confirmation and safety flows live. A live
/// throughput sparkline is fed by a bounded ring buffer; the measurement reporter never
/// calls UI code.
/// </summary>
public static class TuiGuiSurface
{
    private const long QuickSampleBytes = 512L * 1024 * 1024;
    private const long Megabyte = 1024L * 1024L;

    public static async Task<string?> RunAsync(TuiContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        cancellationToken.ThrowIfCancellationRequested();

        using IApplication app = Terminal.Gui.App.Application.Create();
        app.Init();

        var colors = TuiGuiTheme.FromTheme(TuiThemeManager.Current, TuiThemeManager.ColorMode);
        using var window = new Window
        {
            Title = context.L("Nav.SurfaceTest"),
            X = 0, Y = 0, Width = Dim.Fill(), Height = Dim.Fill()
        };
        window.SetScheme(TuiGuiTheme.ToTerminalScheme(colors));

        var disk = context.Selection.SelectedDisk;
        var sep = TuiDashboardFormats.Separator(TuiThemeManager.SupportsUnicode);
        var header = new Label
        {
            X = 1, Y = 0, Width = Dim.Fill(2), Height = 1,
            Text = disk == null
                ? context.L("Tui.Surface.NoDisk")
                : $"{disk.Name}{sep}{disk.Path}{sep}{TuiFormats.Capacity(disk.TotalSize)}"
        };
        var noteLabel = new Label
        {
            X = 1, Y = 1, Width = Dim.Fill(2), Height = 2,
            Text = context.L("Tui.Surface.ReadOnlyNote")
        };
        var progressLabel = new Label
        {
            X = 1, Y = 3, Width = Dim.Fill(2), Height = 1
        };
        var sparklineLabel = new Label
        {
            X = 1, Y = 4, Width = Dim.Fill(2), Height = 2
        };
        var statusLabel = new Label
        {
            X = 1, Y = 6, Width = Dim.Fill(2), Height = 1
        };
        var resultLabel = new Label
        {
            X = 1, Y = 7, Width = Dim.Fill(2), Height = Dim.Fill(5)
        };
        window.Add(header, noteLabel, progressLabel, sparklineLabel, statusLabel, resultLabel);

        var actions = new FrameView
        {
            X = 0, Y = Pos.AnchorEnd(5), Width = Dim.Fill(), Height = 5
        };
        var actionsBody = TuiGuiLayout.CreateBody(actions);
        var startFullButton = new Button
        {
            X = 1, Y = 0,
            Text = context.L("Tui.Surface.StartFull")
        };
        var quickButton = new Button
        {
            X = Pos.Right(startFullButton) + 1, Y = 0,
            Text = context.L("Tui.Surface.StartQuick")
        };
        var fullTestButton = new Button
        {
            X = 1, Y = 1,
            Text = context.L("Tui.Surface.FullTest")
        };
        var stopButton = new Button
        {
            X = Pos.Right(fullTestButton) + 1, Y = 1,
            Text = context.L("Tui.Surface.Stop")
        };
        var classicButton = new Button
        {
            X = 1, Y = 2,
            Text = context.L("Tui.Surface.Classic")
        };
        var backButton = new Button
        {
            X = Pos.Right(classicButton) + 1, Y = 2,
            Text = context.L("Tui.Surface.Back"),
            IsDefault = true
        };
        actionsBody.Add(startFullButton, quickButton, fullTestButton, stopButton, classicButton, backButton);
        window.Add(actions);

        string? nextScreen = null;
        bool disposed = false;
        object? timerToken = null;
        CancellationTokenSource? runningCts = null;
        TuiSurfaceTestReport? lastReport = null;
        SurfacePersistenceOutcome? lastSaved = null;
        string? saveError = null;
        string statusText = string.Empty;
        SmartaData? smart = null;
        var progressState = new TuiSurfaceProgressState();
        var series = new TuiLiveSeries(capacity: 300);

        void UpdateButtons()
        {
            var running = runningCts != null;
            startFullButton.Enabled = disk != null && !running;
            quickButton.Enabled = disk != null && !running;
            fullTestButton.Enabled = disk != null && !running;
            stopButton.Enabled = running;
            classicButton.Enabled = !running;
            backButton.Enabled = !running;
        }

        void UpdateSparkline()
        {
            var width = Math.Max(20, context.Io.Width - 4);
            var snapshot = series.Snapshot(maxPoints: width);
            sparklineLabel.Text = context.L("Tui.Surface.Chart") + ": " +
                                  TuiSparkline.Render(snapshot, width, TuiThemeManager.SupportsUnicode);
        }

        void UpdateLive()
        {
            var snapshot = progressState.Snapshot();
            progressLabel.Text = runningCts != null && !snapshot.HasSample
                ? context.L("Tui.Surface.Running")
                : TuiSurfaceModel.FormatProgress(snapshot, context);
            UpdateSparkline();
            app.LayoutAndDraw();
        }

        void UpdateAll()
        {
            var snapshot = progressState.Snapshot();
            progressLabel.Text = runningCts != null && !snapshot.HasSample
                ? context.L("Tui.Surface.Running")
                : TuiSurfaceModel.FormatProgress(snapshot, context);
            statusLabel.Text = statusText;
            UpdateSparkline();
            var lines = new List<string>();
            if (lastReport != null)
                lines.AddRange(TuiSurfaceModel.FormatResult(lastReport, lastSaved, context));
            if (saveError != null)
                lines.Add(context.L("Tui.Surface.SaveFailed", saveError));
            resultLabel.Text = string.Join(Environment.NewLine, lines);
            UpdateButtons();
            app.LayoutAndDraw();
        }

        void FinishRun(CancellationTokenSource cts)
        {
            TuiMeasurementActivityTracker.Complete();
            if (ReferenceEquals(runningCts, cts))
                runningCts = null;
            cts.Dispose();
            UpdateAll();
        }

        void CancelRun()
        {
            if (runningCts == null) return;
            statusText = context.L("Tui.Surface.Cancelling");
            statusLabel.Text = statusText;
            runningCts.Cancel();
            app.LayoutAndDraw();
        }

        void Close()
        {
            if (runningCts != null)
            {
                CancelRun();
                return;
            }
            disposed = true;
            if (timerToken != null) app.RemoveTimeout(timerToken);
            nextScreen = null;
            app.RequestStop(window);
        }

        void LoadSmart()
        {
            if (disk == null || !disk.SupportsSmart) return;
            _ = Task.Run(async () =>
            {
                try
                {
                    var data = await context.UseScopedAsync(async services =>
                    {
                        var smartCheck = services.GetRequiredService<SmartCheckService>();
                        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                        timeout.CancelAfter(TimeSpan.FromSeconds(20));
                        return await smartCheck.GetSmartaDataSnapshotAsync(disk, timeout.Token)
                            .ConfigureAwait(false);
                    }).ConfigureAwait(false);
                    app.Invoke(() => { if (!disposed) smart = data; });
                }
                catch (Exception ex) when (ex is OperationCanceledException or IOException or InvalidOperationException)
                {
                    // SMART metadata is optional; surface testing works without it.
                }
            }, CancellationToken.None);
        }

        void StartRun(long? maxBytes, TuiSurfaceOperation operation = TuiSurfaceOperation.ReadScan,
            PhysicalTargetIdentity? expectedIdentity = null)
        {
            if (disk == null || runningCts != null) return;
            var runner = context.GetService<ITuiSurfaceTestRunner>();
            if (runner == null)
            {
                statusText = context.L("Tui.Surface.NoService");
                UpdateAll();
                return;
            }

            var options = new TuiSurfaceTestOptions(operation, Megabyte, maxBytes);
            var runCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            runningCts = runCts;
            TuiMeasurementActivityTracker.Start(context.L("Tui.Surface.Title"), disk.Name);
            series.Clear();
            progressState.Reset();
            lastReport = null;
            lastSaved = null;
            saveError = null;
            statusText = context.L("Tui.Surface.Running");
            resultLabel.Text = string.Empty;
            UpdateAll();

            _ = Task.Run(async () =>
            {
                try
                {
                    var reporter = new Progress<SurfaceTestProgress>(update =>
                    {
                        progressState.Update(update);
                        TuiMeasurementActivityTracker.Report(
                            update.PercentComplete, update.Phase, update.CurrentThroughputMbps);
                        series.Add(update.CurrentThroughputMbps > 0 ? update.CurrentThroughputMbps : null);
                    });
                    var report = await runner.RunAsync(disk.Path, disk.TotalSize, options, reporter, runCts.Token)
                        .ConfigureAwait(false);

                    SurfacePersistenceOutcome? saved = null;
                    string? persistenceError = null;
                    if (report.Completed)
                    {
                        try
                        {
                            saved = await context.UseScopedAsync(async services =>
                            {
                                var persister = services.GetRequiredService<SurfaceResultPersistenceService>();
                                var result = TuiSurfaceResultMapper.Create(disk, smart, report);
                                return await persister.PersistAsync(disk, smart, result, runCts.Token)
                                    .ConfigureAwait(false);
                            }).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException)
                        {
                            throw;
                        }
                        catch (Exception ex) when (ex is IOException or InvalidOperationException or DbUpdateException or UnauthorizedAccessException)
                        {
                            persistenceError = ex.Message;
                        }
                    }

                    app.Invoke(() =>
                    {
                        if (disposed) return;
                        lastReport = report;
                        lastSaved = saved;
                        saveError = persistenceError;
                        statusText = report.Completed
                            ? string.Empty
                            : report.Cancelled
                                ? context.L("Tui.Surface.Cancelled")
                                : context.L("Tui.Surface.Failed", report.FailureMessage ?? string.Empty);
                        if (saved != null)
                        {
                            context.Selection.SelectedDiskCardId = saved.CardId;
                            context.Selection.SelectedTestSessionId = saved.SessionId;
                            context.Selection.SelectedCertificateId = null;
                        }
                        bool offerPartition = operation == TuiSurfaceOperation.WriteVerify &&
                            report.Completed && report.ErrorCount == 0 && saved != null &&
                            expectedIdentity != null;
                        FinishRun(runCts);
                        if (offerPartition)
                        {
                            var capturedIdentity = expectedIdentity!;
                            app.AddTimeout(TimeSpan.Zero, () =>
                            {
                                _ = OfferPartitionAsync(capturedIdentity);
                                return false;
                            });
                        }
                    });
                }
                catch (OperationCanceledException)
                {
                    app.Invoke(() =>
                    {
                        if (disposed) return;
                        statusText = context.L("Tui.Surface.Cancelled");
                        FinishRun(runCts);
                    });
                }
                catch (Exception ex)
                {
                    app.Invoke(() =>
                    {
                        if (disposed) return;
                        statusText = context.L("Tui.Surface.Failed", ex.Message);
                        FinishRun(runCts);
                    });
                }
            }, CancellationToken.None);
        }

        async Task OfferPartitionAsync(PhysicalTargetIdentity expectedIdentity)
        {
            if (disposed || disk == null) return;
            try
            {
                var sanitizer = context.GetRequiredService<IDiskSanitizationService>();
                var prepared = await PostTestPartitionPreparation.OfferAsync(
                    context, sanitizer, disk.Path, disk.Name, cancellationToken,
                    SanitizationTargetIdentity.FromDrive(disk),
                    (devicePath, ct) => context.UseScopedAsync(provider => new PhysicalTargetGuard(
                        provider.GetRequiredService<IDiskDetectionService>(),
                        provider.GetRequiredService<ISettingsService>(),
                        provider.GetService<ISmartaProvider>()).VerifyAsync(expectedIdentity, devicePath, ct)))
                    .ConfigureAwait(false);
                app.Invoke(() =>
                {
                    if (prepared?.Success == true)
                        statusText = context.L("Tui.Surface.PartitionCreated", prepared.FileSystem ?? string.Empty);
                    else if (prepared is { Success: false })
                        statusText = context.L("Tui.Surface.PartitionFailed", prepared.ErrorMessage ?? string.Empty);
                    UpdateAll();
                });
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException)
            {
                app.Invoke(() =>
                {
                    statusText = context.L("Tui.Surface.PartitionFailed", ex.Message);
                    UpdateAll();
                });
            }
        }

        async Task StartDestructiveAsync()
        {
            if (disk == null || runningCts != null) return;
            if (disk.IsSystemDisk)
            {
                context.Dialogs.Error(context.L("Tui.Surface.FullTestTitle"),
                    context.L("Tui.Surface.SystemDiskBlocked"));
                return;
            }
            var expectedIdentity = PhysicalTargetIdentity.Capture(disk);
            if (!context.Dialogs.Confirm(
                    context.L("Tui.Surface.FullTestTitle"),
                    context.L("Tui.Surface.FullTestConfirm", disk.Name, disk.Path, TuiFormats.Capacity(disk.TotalSize)),
                    danger: true))
                return;
            try
            {
                await context.UseScopedAsync(provider => new PhysicalTargetGuard(
                    provider.GetRequiredService<IDiskDetectionService>(),
                    provider.GetRequiredService<ISettingsService>(),
                    provider.GetService<ISmartaProvider>()).VerifyAsync(expectedIdentity, disk.Path, cancellationToken))
                    .ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
            {
                context.Dialogs.Error(context.L("Tui.Surface.FullTestTitle"), ex.Message);
                return;
            }
            StartRun(null, TuiSurfaceOperation.WriteVerify, expectedIdentity);
        }

        startFullButton.Accepted += (_, _) => StartRun(null);
        quickButton.Accepted += (_, _) => StartRun(QuickSampleBytes);
        fullTestButton.Accepted += async (_, _) => await StartDestructiveAsync().ConfigureAwait(false);
        stopButton.Accepted += (_, _) => CancelRun();
        classicButton.Accepted += (_, _) =>
        {
            if (runningCts != null) return;
            disposed = true;
            if (timerToken != null) app.RemoveTimeout(timerToken);
            nextScreen = Screens.ScreenIds.SurfaceTest;
            app.RequestStop(window);
        };
        backButton.Accepted += (_, _) => Close();
        window.KeyDown += (_, key) =>
        {
            if (TuiDashboardShortcuts.Map(key.KeyCode) != TuiDashboardShortcut.Exit) return;
            key.Handled = true;
            if (runningCts != null)
                CancelRun();
            else
                Close();
        };

        timerToken = app.AddTimeout(TimeSpan.FromMilliseconds(200), () =>
        {
            if (disposed) return false;
            if (runningCts != null)
                UpdateLive();
            return true;
        });
        app.AddTimeout(TimeSpan.Zero, () =>
        {
            LoadSmart();
            return false;
        });

        UpdateAll();
#pragma warning disable CA2016
        app.Run(window);
#pragma warning restore CA2016
        disposed = true;
        if (runningCts != null)
        {
            try { runningCts.Cancel(); } catch (ObjectDisposedException) { }
        }
        if (timerToken != null) app.RemoveTimeout(timerToken);
        await Task.CompletedTask;
        return nextScreen;
    }
}
