using System.Globalization;
using DiskChecker.Application.Services;
using DiskChecker.Core.Models;
using DiskChecker.TUI.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Terminal.Gui.App;
using Terminal.Gui.Drivers;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace DiskChecker.TUI.App;

/// <summary>Thread-safe live progress snapshot written by the measurement callback.</summary>
public sealed record TuiSeekProgressSnapshot(
    double Percent,
    int SeeksCompleted,
    int TotalSeeks,
    double AverageLatencyMs,
    TimeSpan? Elapsed,
    bool HasSample);

/// <summary>
/// Measurement-side progress mailbox. The seek callback only calls <see cref="Update"/>
/// (brief lock, no UI dispatch); the Terminal.Gui timer snapshots it when rendering.
/// </summary>
public sealed class TuiSeekProgressState
{
    private readonly object _gate = new();
    private TuiSeekProgressSnapshot _snapshot = new(0, 0, 0, 0, null, false);

    public void Reset()
    {
        lock (_gate) _snapshot = new TuiSeekProgressSnapshot(0, 0, 0, 0, null, false);
    }

    public void Update(SeekTestProgress progress)
    {
        ArgumentNullException.ThrowIfNull(progress);
        lock (_gate)
        {
            _snapshot = new TuiSeekProgressSnapshot(
                progress.PercentComplete,
                progress.SeeksCompleted,
                progress.TotalSeeks,
                progress.CurrentAverageLatencyMs,
                progress.Elapsed,
                true);
        }
    }

    public TuiSeekProgressSnapshot Snapshot()
    {
        lock (_gate) return _snapshot;
    }
}

/// <summary>Pure request building and progress/result formatting for native seek tests.</summary>
public static class TuiSeekModel
{
    public static SeekTestRequest BuildRequest(CoreDriveInfo disk, SeekTestRecommendation recommendation)
    {
        ArgumentNullException.ThrowIfNull(recommendation);
        return BuildRequest(disk, recommendation, recommendation.RecommendedType);
    }

    public static SeekTestRequest BuildRequest(
        CoreDriveInfo disk, SeekTestRecommendation? recommendation, SeekTestType selectedType)
    {
        ArgumentNullException.ThrowIfNull(disk);
        int count = ResolveSeekCount(recommendation, selectedType);
        int skip = recommendation?.RecommendedSkipSegments > 0 ? recommendation.RecommendedSkipSegments : 1000;
        return new SeekTestRequest
        {
            Drive = disk,
            TestType = selectedType,
            SeekCount = count,
            SkipSegments = skip,
            BlockSizeBytes = 4096,
            CollectLatencySamples = true,
            TimeoutSeconds = Math.Max(60, count / 10 + 30),
        };
    }

    public static int ResolveSeekCount(SeekTestRecommendation? recommendation, SeekTestType selectedType) =>
        recommendation != null && recommendation.RecommendedType == selectedType
            ? recommendation.RecommendedSeekCount
            : DefaultSeekCount(selectedType);

    public static int DefaultSeekCount(SeekTestType type) => type switch
    {
        SeekTestType.Random => 1500,
        _ => 1000
    };

    public static SeekTestType NextType(SeekTestType type) => type switch
    {
        SeekTestType.FullStroke => SeekTestType.Random,
        SeekTestType.Random => SeekTestType.Skip,
        _ => SeekTestType.FullStroke
    };

    public static string TypeName(SeekTestType type, TuiContext context) =>
        context.L("Tui.Seek.Type." + type);

    public static string TypeDescription(SeekTestType type, TuiContext context) =>
        context.L("Tui.Seek.TypeDescription." + type);

    public static string FormatProgress(TuiSeekProgressSnapshot progress, TuiContext context)
    {
        ArgumentNullException.ThrowIfNull(progress);
        ArgumentNullException.ThrowIfNull(context);
        if (!progress.HasSample) return context.L("Tui.Seek.Progress.Idle");
        return context.L("Tui.Seek.Progress",
            progress.Percent.ToString("F1", CultureInfo.InvariantCulture),
            progress.SeeksCompleted,
            progress.TotalSeeks,
            TuiFormats.Latency(progress.AverageLatencyMs),
            TuiFormats.Duration(progress.Elapsed ?? TimeSpan.Zero));
    }

    public static string FormatOutcomeStatus(SeekTestResult result, bool userCancelled, TuiContext context)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(context);
        if (result.IsCompleted)
        {
            return string.Empty;
        }
        if (userCancelled)
        {
            return context.L("Tui.Seek.Cancelled");
        }

        string message = context.L("Tui.Seek.Failed", result.Notes ?? string.Empty);
        return TuiDiskFailureText.AppendAdvice(context, message, result.FailureAdviceKey);
    }

    public static IReadOnlyList<string> FormatResult(
        SeekTestResult result, SeekPersistenceOutcome? saved, TuiContext context)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(context);
        var lines = new List<string>();
        if (result.IsCompleted)
        {
            var na = context.L("Report.Label.NA");
            string Lat(double value) => result.Samples.Count == 0 && value == 0
                ? na
                : TuiFormats.Latency(value);

            lines.Add(context.L("Tui.Seek.Result.Line",
                Lat(result.AverageLatencyMs),
                Lat(result.MedianLatencyMs),
                Lat(result.P95LatencyMs),
                Lat(result.P99LatencyMs),
                Lat(result.MinLatencyMs),
                Lat(result.MaxLatencyMs),
                result.ErrorCount.ToString(CultureInfo.InvariantCulture)));
        }
        if (saved != null)
            lines.Add(context.L("Tui.Seek.Saved", saved.Grade, saved.SessionId));
        return lines;
    }
}

/// <summary>
/// Native Terminal.Gui seek test: real SeekTestService measurement, live latency sparkline
/// fed by a bounded ring buffer and shared persistence/certificate saving. The measurement
/// callback never touches UI; a Terminal.Gui timeout polls a thread-safe snapshot.
/// Custom patterns and detailed classic views remain available via the classic handoff.
/// </summary>
public static class TuiGuiSeek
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
            Title = context.L("Nav.SeekTest"),
            X = 0, Y = 0, Width = Dim.Fill(), Height = Dim.Fill()
        };
        window.SetScheme(TuiGuiTheme.ToTerminalScheme(colors));

        var disk = context.Selection.SelectedDisk;
        var header = new Label
        {
            X = 1, Y = 0, Width = Dim.Fill(2), Height = 1,
            Text = disk == null
                ? context.L("Tui.Seek.NoDisk")
                : $"{disk.Name}{TuiDashboardFormats.Separator(TuiThemeManager.SupportsUnicode)}{disk.Path}{TuiDashboardFormats.Separator(TuiThemeManager.SupportsUnicode)}{TuiFormats.Capacity(disk.TotalSize)}"
        };
        var recommendationLabel = new Label
        {
            X = 1, Y = 1, Width = Dim.Fill(2), Height = 4
        };
        var progressLabel = new Label
        {
            X = 1, Y = 5, Width = Dim.Fill(2), Height = 1
        };
        var sparklineLabel = new Label
        {
            X = 1, Y = 6, Width = Dim.Fill(2), Height = 2
        };
        var statusLabel = new Label
        {
            X = 1, Y = 8, Width = Dim.Fill(2), Height = 1
        };
        var resultLabel = new Label
        {
            X = 1, Y = 9, Width = Dim.Fill(2), Height = Dim.Fill(9)
        };
        window.Add(header, recommendationLabel, progressLabel, sparklineLabel, statusLabel, resultLabel);

        var actions = new FrameView
        {
            X = 0, Y = Pos.AnchorEnd(9), Width = Dim.Fill(), Height = 9
        };
        var actionsBody = TuiGuiLayout.CreateBody(actions);
        var selectedType = SeekTestType.FullStroke;
        var typeButton = new Button
        {
            X = 1, Y = 0,
            Text = context.L("Tui.Seek.TypeButton", TuiSeekModel.TypeName(selectedType, context))
        };
        var startButton = new Button
        {
            X = 1, Y = 2,
            Text = context.L("Tui.Seek.Start")
        };
        var cancelButton = new Button
        {
            X = Pos.Right(startButton) + 1, Y = 2,
            Text = context.L("Tui.Seek.Cancel")
        };
        var refreshButton = new Button
        {
            X = 1, Y = 4,
            Text = context.L("Common.Refresh")
        };
        var classicButton = new Button
        {
            X = Pos.Right(refreshButton) + 1, Y = 4,
            Text = context.L("Tui.Seek.Classic")
        };
        var backButton = new Button
        {
            X = 1, Y = 6,
            Text = context.L("Tui.Seek.Back")
        };
        TuiGuiLayout.AddActionButtons(actionsBody, typeButton, startButton, cancelButton, refreshButton, classicButton, backButton);
        window.Add(actions);

        string? nextScreen = null;
        bool disposed = false;
        object? timerToken = null;
        SeekTestRecommendation? recommendation = null;
        string? recommendationError = null;
        SeekTestResult? lastResult = null;
        SeekPersistenceOutcome? lastSaved = null;
        string? saveError = null;
        string statusText = string.Empty;
        CancellationTokenSource? runningCts = null;
        var progressState = new TuiSeekProgressState();
        var series = new TuiLiveSeries(capacity: 300);

        void UpdateRecommendationLabel()
        {
            if (disk == null)
            {
                recommendationLabel.Text = context.L("Tui.Seek.NoDisk");
                return;
            }
            if (recommendation == null)
            {
                recommendationLabel.Text = string.Join(Environment.NewLine,
                    recommendationError != null
                        ? context.L("Tui.Seek.Failed", recommendationError)
                        : context.L("Tui.Seek.Loading"),
                    TuiSeekModel.TypeDescription(selectedType, context));
                return;
            }

            var stateKey = recommendation.IsTooFragile
                ? "Tui.Seek.Status.Fragile"
                : recommendation.IsConservative ? "Tui.Seek.Status.Conservative" : "Tui.Seek.Status.Full";
            recommendationLabel.Text = string.Join(Environment.NewLine,
                context.L("Tui.Seek.Recommendation",
                    recommendation.RecommendedType,
                    recommendation.RecommendedSeekCount,
                    context.L(stateKey)),
                TuiFormats.Ellipsis(recommendation.Rationale, Math.Max(20, context.Io.Width - 4)),
                TuiSeekModel.TypeDescription(selectedType, context));
        }

        void UpdateButtons()
        {
            var running = runningCts != null;
            startButton.Enabled = disk != null && recommendation?.IsTooFragile != true && !running;
            cancelButton.Enabled = running;
            typeButton.Enabled = !running;
            refreshButton.Enabled = !running && disk != null;
            classicButton.Enabled = !running;
            backButton.Enabled = !running;
            string typeName = TuiSeekModel.TypeName(selectedType, context);
            int seekCount = TuiSeekModel.ResolveSeekCount(recommendation, selectedType);
            typeButton.Text = context.L("Tui.Seek.TypeButton", typeName);
            startButton.Text = disk == null
                ? context.L("Tui.Seek.Start")
                : context.L("Tui.Seek.StartSelected", typeName, seekCount);
        }

        void UpdateSparkline()
        {
            var width = Math.Max(20, context.Io.Width - 4);
            var snapshot = series.Snapshot(maxPoints: width);
            sparklineLabel.Text = context.L("Tui.Seek.Chart") + ": " +
                                  TuiSparkline.Render(snapshot, width, TuiThemeManager.SupportsUnicode);
        }

        void UpdateLive()
        {
            var snapshot = progressState.Snapshot();
            progressLabel.Text = runningCts != null && !snapshot.HasSample
                ? context.L("Tui.Seek.Running")
                : TuiSeekModel.FormatProgress(snapshot, context);
            UpdateSparkline();
            app.LayoutAndDraw();
        }

        void UpdateResult()
        {
            var lines = new List<string>();
            if (lastResult != null)
                lines.AddRange(TuiSeekModel.FormatResult(lastResult, lastSaved, context));
            if (saveError != null)
                lines.Add(context.L("Tui.Seek.SaveFailed", saveError));
            resultLabel.Text = string.Join(Environment.NewLine, lines);
        }

        void UpdateAll()
        {
            UpdateRecommendationLabel();
            progressLabel.Text = runningCts != null && !progressState.Snapshot().HasSample
                ? context.L("Tui.Seek.Running")
                : TuiSeekModel.FormatProgress(progressState.Snapshot(), context);
            statusLabel.Text = statusText;
            UpdateSparkline();
            UpdateResult();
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
            statusText = context.L("Tui.Seek.Cancelling");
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

        void LoadRecommendation()
        {
            if (disk == null)
            {
                UpdateAll();
                return;
            }
            var seekService = context.GetService<SeekTestService>();
            if (seekService == null)
            {
                recommendation = null;
                recommendationError = null;
                statusText = context.L("Tui.Seek.NoService");
                UpdateAll();
                return;
            }

            recommendation = null;
            recommendationError = null;
            statusText = string.Empty;
            UpdateAll();
            _ = Task.Run(async () =>
            {
                try
                {
                    var result = await seekService.GetRecommendationAsync(disk, CancellationToken.None)
                        .ConfigureAwait(false);
                    app.Invoke(() =>
                    {
                        if (disposed) return;
                        recommendation = result;
                        recommendationError = null;
                        statusText = result.IsTooFragile ? context.L("Tui.Seek.TooFragile") : string.Empty;
                        UpdateAll();
                    });
                }
                catch (Exception ex)
                {
                    app.Invoke(() =>
                    {
                        if (disposed) return;
                        recommendation = null;
                        recommendationError = ex.Message;
                        statusText = context.L("Tui.Seek.Failed", ex.Message);
                        UpdateAll();
                    });
                }
            }, CancellationToken.None);
        }

        void StartRun()
        {
            if (disk == null || recommendation?.IsTooFragile == true || runningCts != null)
                return;
            var seekService = context.GetService<SeekTestService>();
            if (seekService == null)
            {
                statusText = context.L("Tui.Seek.NoService");
                UpdateAll();
                return;
            }

            var request = TuiSeekModel.BuildRequest(disk, recommendation, selectedType);
            var runCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            runningCts = runCts;
            TuiMeasurementActivityTracker.Start(context.L("Tui.Seek.Title"), disk.Name);
            series.Clear();
            progressState.Reset();
            lastResult = null;
            lastSaved = null;
            saveError = null;
            statusText = context.L("Tui.Seek.Running");
            resultLabel.Text = string.Empty;
            UpdateAll();

            _ = Task.Run(async () =>
            {
                try
                {
                    var result = await seekService.RunAsync(request, progress =>
                    {
                        progressState.Update(progress);
                        TuiMeasurementActivityTracker.Report(
                            progress.PercentComplete, latencyMs: progress.CurrentAverageLatencyMs);
                        if (progress.LatestSample is { } sample)
                            series.Add(sample.HasError ? null : sample.LatencyMs);
                    }, runCts.Token).ConfigureAwait(false);

                    SeekPersistenceOutcome? saved = null;
                    string? persistenceError = null;
                    if (result.IsCompleted)
                    {
                        try
                        {
                            saved = await context.UseScopedAsync(async services =>
                            {
                                var persister = services.GetRequiredService<SeekResultPersistenceService>();
                                return await persister.PersistAsync(disk, result.SmartaData, result, runCts.Token)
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
                        lastResult = result;
                        lastSaved = saved;
                        saveError = persistenceError;
                        statusText = result.IsCompleted
                            ? string.Empty
                            : TuiSeekModel.FormatOutcomeStatus(result, runCts.Token.IsCancellationRequested, context);
                        if (saved != null)
                        {
                            context.Selection.SelectedDiskCardId = saved.CardId;
                            context.Selection.SelectedTestSessionId = saved.SessionId;
                            context.Selection.SelectedCertificateId = saved.CertificateId;
                        }
                        FinishRun(runCts);
                    });
                }
                catch (OperationCanceledException)
                {
                    app.Invoke(() =>
                    {
                        if (disposed) return;
                        statusText = context.L("Tui.Seek.Cancelled");
                        FinishRun(runCts);
                    });
                }
                catch (Exception ex)
                {
                    app.Invoke(() =>
                    {
                        if (disposed) return;
                        statusText = context.L("Tui.Seek.Failed", ex.Message);
                        FinishRun(runCts);
                    });
                }
            }, CancellationToken.None);
        }

        typeButton.Accepted += (_, _) =>
        {
            if (runningCts != null) return;
            selectedType = TuiSeekModel.NextType(selectedType);
            UpdateAll();
        };
        startButton.Accepted += (_, _) => StartRun();
        cancelButton.Accepted += (_, _) => CancelRun();
        refreshButton.Accepted += (_, _) => LoadRecommendation();
        classicButton.Accepted += (_, _) =>
        {
            if (runningCts != null) return;
            disposed = true;
            if (timerToken != null) app.RemoveTimeout(timerToken);
            nextScreen = Screens.ScreenIds.SeekTest;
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

        UpdateAll();
        app.AddTimeout(TimeSpan.Zero, () =>
        {
            LoadRecommendation();
            return false;
        });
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
