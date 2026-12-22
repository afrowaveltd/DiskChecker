using System.Globalization;
using System.Runtime.ExceptionServices;
using System.Text;
using DiskChecker.Core.Interfaces;
using DiskChecker.Core.Services;
using DiskChecker.TUI.Screens;
using Microsoft.EntityFrameworkCore;
using Terminal.Gui.App;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace DiskChecker.TUI.App;

/// <summary>Pure, localizable presentation for the native absolute destructive test.</summary>
public static class TuiAbsoluteDestructiveModel
{
    public static string Describe(TuiContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.L("Tui.AbsoluteDestructive.Native.Description");
    }

    public static string FormatHeader(CoreDriveInfo? disk, TuiContext context, bool unicode)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (disk == null)
            return context.L("Tui.AbsoluteDestructive.Native.NoDisk");
        string sep = TuiDashboardFormats.Separator(unicode);
        return $"{disk.Name}{sep}{disk.Path}{sep}{TuiFormats.Capacity(disk.TotalSize)}";
    }

    public static IReadOnlyList<string> FormatProgress(
        TuiProgressSnapshot snapshot, TuiContext context, bool unicode)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(context);
        string line1 = context.L("Tui.AbsoluteDestructive.Native.ProgressLine",
            snapshot.Percent.ToString("F0", CultureInfo.InvariantCulture),
            snapshot.Phase,
            snapshot.SpeedText,
            snapshot.TemperatureText);
        string line2 = context.L("Tui.AbsoluteDestructive.Native.ProgressMetrics",
            snapshot.ElapsedText, snapshot.EtaText, snapshot.Errors, snapshot.Detail);
        if (!unicode)
        {
            line1 = line1.Replace("·", "|", StringComparison.Ordinal);
            line2 = line2.Replace("·", "|", StringComparison.Ordinal);
        }
        return new[] { line1, line2 };
    }

    public static IReadOnlyList<string> FormatResult(
        string status,
        string grade,
        double score,
        SanitizationResult? sanitize1,
        SanitizationResult? sanitize2,
        IReadOnlyDictionary<SeekTestType, SeekTestResult> seeks,
        int minTemperature,
        int maxTemperature,
        DiskCertificate? certificate,
        bool certificatePdfSaved,
        string? certificatePdfWarning,
        TuiContext context)
    {
        ArgumentNullException.ThrowIfNull(seeks);
        ArgumentNullException.ThrowIfNull(context);
        var lines = new List<string>();
        if (!string.IsNullOrWhiteSpace(status))
            lines.Add(status);
        if (!string.IsNullOrWhiteSpace(grade) && grade != "-")
        {
            lines.Add(context.L("Tui.AbsoluteDestructive.Native.GradeScore",
                grade, score.ToString("F0", CultureInfo.InvariantCulture)));
        }
        if (sanitize1 != null)
            AddSanitize(lines, context.L("Tui.AbsoluteDestructive.Native.Sanitize1"), sanitize1, context);
        if (sanitize2 != null)
            AddSanitize(lines, context.L("Tui.AbsoluteDestructive.Native.Sanitize2"), sanitize2, context);
        foreach (var pair in seeks.OrderBy(pair => (int)pair.Key))
        {
            lines.Add(context.L("Tui.AbsoluteDestructive.Native.SeekResult",
                context.L("Tui.Seek.Type." + pair.Key),
                pair.Value.AverageLatencyMs.ToString("F2", CultureInfo.InvariantCulture),
                pair.Value.P95LatencyMs.ToString("F2", CultureInfo.InvariantCulture),
                pair.Value.ErrorCount));
        }
        if (maxTemperature > 0)
        {
            lines.Add(context.L("Tui.AbsoluteDestructive.Native.Temperature",
                $"{minTemperature}–{maxTemperature} °C"));
        }
        if (certificate != null)
        {
            lines.Add(context.L("Tui.AbsoluteDestructive.Native.CertificateLine",
                certificate.CertificateNumber ?? string.Empty));
            if (certificatePdfSaved)
                lines.Add(context.L("Tui.AbsoluteDestructive.Native.PdfSaved"));
            else if (!string.IsNullOrWhiteSpace(certificatePdfWarning))
                lines.Add(context.L("Tui.AbsoluteDestructive.Native.PdfFailed", certificatePdfWarning!));
        }
        return lines;
    }

    private static void AddSanitize(
        List<string> lines, string label, SanitizationResult result, TuiContext context)
    {
        lines.Add(context.L("Tui.AbsoluteDestructive.Native.SanitizeResult",
            label,
            result.WriteSpeedMBps.ToString("F1", CultureInfo.InvariantCulture),
            result.ReadSpeedMBps.ToString("F1", CultureInfo.InvariantCulture),
            result.ErrorsDetected));
    }
}

/// <summary>
/// Native Terminal.Gui absolute destructive test. It drives the same tested workflow as the
/// classic screen: two zero-fill+verify sanitizations, three seek patterns, SMART before/after,
/// session/certificate persistence and the optional post-test GPT preparation. Safety matches
/// the native full surface test: the confirmed target identity is bound before confirmation
/// and re-verified fail-closed before every sanitization and seek phase, and the system disk is
/// refused. Progress is rendered from a thread-safe snapshot; all UI work stays on the UI loop.
/// </summary>
public static class TuiGuiAbsoluteDestructive
{
    public static async Task<string?> RunAsync(TuiContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        cancellationToken.ThrowIfCancellationRequested();

        var workflow = new AbsoluteDestructiveScreen();
        var disk = context.Selection.SelectedDisk;
        workflow._status = context.L("Tui.AbsoluteDestructive.Status.Ready");

        using IApplication app = Terminal.Gui.App.Application.Create();
        app.Init();

        var colors = TuiGuiTheme.FromTheme(TuiThemeManager.Current, TuiThemeManager.ColorMode);
        using var window = new Window
        {
            Title = TuiGuiText.ForTerminal(context.L("Nav.DestructiveTest")) ?? context.L("Nav.DestructiveTest"),
            X = 0, Y = 0, Width = Dim.Fill(), Height = Dim.Fill()
        };
        window.SetScheme(TuiGuiTheme.ToTerminalScheme(colors));

        var header = new Label
        {
            X = 1, Y = 0, Width = Dim.Fill(2), Height = 1,
            Text = TuiAbsoluteDestructiveModel.FormatHeader(disk, context, TuiThemeManager.SupportsUnicode)
        };
        var description = new Label
        {
            X = 1, Y = 1, Width = Dim.Fill(2), Height = 3,
            Text = Wrap(TuiAbsoluteDestructiveModel.Describe(context), Math.Max(20, context.Io.Width - 4), 3)
        };
        var progressLabel = new Label
        {
            X = 1, Y = 4, Width = Dim.Fill(2), Height = 2
        };
        var chartLabel = new Label
        {
            X = 1, Y = 6, Width = Dim.Fill(2), Height = 5
        };
        var statusLabel = new Label
        {
            X = 1, Y = 11, Width = Dim.Fill(2), Height = 1,
            Text = context.L("Tui.AbsoluteDestructive.Status.Ready")
        };
        var resultLabel = new Label
        {
            X = 1, Y = 12, Width = Dim.Fill(2), Height = Dim.Fill(17)
        };
        window.Add(header, description, progressLabel, chartLabel, statusLabel, resultLabel);

        var actions = new FrameView
        {
            X = 0, Y = Pos.AnchorEnd(5), Width = Dim.Fill(), Height = 5
        };
        var actionsBody = TuiGuiLayout.CreateBody(actions);
        var startButton = new Button
        {
            X = 1, Y = 0,
            Text = context.L("Tui.AbsoluteDestructive.Native.Start")
        };
        var stopButton = new Button
        {
            X = Pos.Right(startButton) + 1, Y = 0,
            Text = context.L("Tui.AbsoluteDestructive.Native.Stop"),
            Enabled = false
        };
        var resultsButton = new Button
        {
            X = 1, Y = 1,
            Text = context.L("Tui.AbsoluteDestructive.Native.Results"),
            Enabled = false
        };
        var certificateButton = new Button
        {
            X = Pos.Right(resultsButton) + 1, Y = 1,
            Text = context.L("Tui.AbsoluteDestructive.Native.Certificate"),
            Enabled = false
        };
        var classicButton = new Button
        {
            X = 1, Y = 2,
            Text = context.L("Tui.AbsoluteDestructive.Native.Classic")
        };
        var backButton = new Button
        {
            X = Pos.Right(classicButton) + 1, Y = 2,
            Text = context.L("Tui.AbsoluteDestructive.Native.Back")
        };
        TuiGuiLayout.AddActionButtons(actionsBody,
            startButton, stopButton, resultsButton, certificateButton, classicButton, backButton);
        window.Add(actions);

        string? nextScreen = null;
        bool disposed = false;
        object? timerToken = null;
        CancellationTokenSource? runningCts = null;
        TuiProgress? progress = null;
        TuiChart? chart = null;
        TuiSeries? writeSeries = null;
        TuiSeries? readSeries = null;
        TuiSeries? seekSeries = null;

        void StopForNavigation(string? target)
        {
            if (runningCts != null) return;
            disposed = true;
            if (timerToken != null)
            {
                app.RemoveTimeout(timerToken);
                timerToken = null;
            }
            nextScreen = target;
            app.RequestStop(window);
        }

        void Close() => StopForNavigation(null);

        void UpdateButtons()
        {
            bool running = runningCts != null;
            startButton.Enabled = disk != null && !running;
            stopButton.Enabled = running;
            resultsButton.Enabled = !running && !string.IsNullOrWhiteSpace(workflow._results);
            certificateButton.Enabled = !running && workflow._certificate != null;
            classicButton.Enabled = !running;
            backButton.Enabled = !running;
        }

        void UpdateLive()
        {
            if (progress == null) return;
            var snapshot = progress.Snapshot();
            progressLabel.Text = string.Join(Environment.NewLine,
                TuiAbsoluteDestructiveModel.FormatProgress(snapshot, context, TuiThemeManager.SupportsUnicode));
            if (TuiThemeManager.SupportsUnicode && chart is { HasData: true })
            {
                int width = Math.Clamp(context.Io.Width - 4, 24, 96);
                chartLabel.Text = string.Join(Environment.NewLine,
                    TuiChartRenderer.BuildLines(chart, width, 5));
            }
            else
            {
                chartLabel.Text = string.Empty;
            }
        }

        void UpdateResult()
        {
            var lines = TuiAbsoluteDestructiveModel.FormatResult(
                string.Empty,
                workflow._grade,
                workflow._score,
                workflow._sanitize1,
                workflow._sanitize2,
                workflow._seeks,
                workflow._minTemperature == int.MaxValue ? 0 : workflow._minTemperature,
                workflow._maxTemperature,
                workflow._certificate,
                workflow._certificatePdfSaved,
                workflow._certificatePdfWarning,
                context);
            resultLabel.Text = string.Join(Environment.NewLine, lines);
        }

        void UpdateAll()
        {
            statusLabel.Text = workflow._status;
            UpdateLive();
            UpdateResult();
            UpdateButtons();
            app.LayoutAndDraw();
        }

        void FinishRun(CancellationTokenSource cts)
        {
            if (ReferenceEquals(runningCts, cts))
                runningCts = null;
            cts.Dispose();
            if (!disposed)
                UpdateAll();
        }

        void CancelRun()
        {
            if (runningCts == null) return;
            workflow._status = context.L("Tui.AbsoluteDestructive.Native.StopRequested");
            statusLabel.Text = workflow._status;
            runningCts.Cancel();
            app.LayoutAndDraw();
        }

        void StartRunAsync()
        {
            if (disk == null)
            {
                TuiGuiDialogs.Warning(app, context, context.L("Tui.AbsoluteDestructive.Native.ConfirmTitle"),
                    context.L("Tui.AbsoluteDestructive.Native.NoDisk"));
                return;
            }
            if (runningCts != null) return;
            if (disk.IsSystemDisk)
            {
                TuiGuiDialogs.Error(app, context, context.L("Tui.AbsoluteDestructive.Native.ConfirmTitle"),
                    context.L("Tui.AbsoluteDestructive.Native.SystemDisk"));
                return;
            }

            workflow._disk = disk;
            // Bind the confirmed workflow to the disk identity shown to the user;
            // every destructive phase re-enumerates and fails closed on mismatch.
            workflow._confirmedTarget = PhysicalTargetIdentity.Capture(disk);
            if (!TuiGuiDialogs.Confirm(app, context,
                    context.L("Tui.AbsoluteDestructive.Native.ConfirmTitle"),
                    context.L("Tui.AbsoluteDestructive.Native.ConfirmBody",
                        disk.Name, disk.Path, TuiFormats.Capacity(disk.TotalSize)),
                    danger: true))
            {
                return;
            }

            var sanitization = context.GetRequiredService<IDiskSanitizationService>();
            var seekService = context.GetRequiredService<SeekTestService>();
            var startedAt = DateTime.UtcNow;
            workflow.ResetRunState();
            progress = workflow.CreateRunProgress(context,
                out chart, out writeSeries, out readSeries, out seekSeries);
            progress.ShowChart = false;

            var runCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            runningCts = runCts;
            workflow._status = context.L("Tui.AbsoluteDestructive.Native.Running");
            progressLabel.Text = string.Empty;
            chartLabel.Text = string.Empty;
            resultLabel.Text = string.Empty;
            UpdateButtons();
            app.LayoutAndDraw();

            var prompts = new TuiPartitionPrompts(
                (title, message, danger) =>
                    OnUi(app, () => TuiGuiDialogs.Confirm(app, context, title, message, danger)),
                (title, message) =>
                    OnUi(app, () =>
                    {
                        TuiGuiDialogs.Warning(app, context, title, message);
                        return 0;
                    }),
                (_, _) => null,
                formats => OnUi(app, () =>
                {
                    int? index = TuiGuiDialogs.Choose(
                        app, context, context.L("PostTest.PrepareTitle"),
                        context.L("PostTest.SelectFsPrompt"), formats);
                    return index is { } chosen && chosen >= 0 && chosen < formats.Count
                        ? formats[chosen]
                        : null;
                }));

            _ = Task.Run(async () =>
            {
                IPowerManagementSession? powerSession = null;
                string? terminalStatus = null;
                try
                {
                    try
                    {
                        string? powerStatusMessage;
                        (powerSession, powerStatusMessage) = await TuiPowerSession.StartAsync(
                            context, runCts.Token,
                            (title, message) => OnUi(app, () =>
                            {
                                TuiGuiDialogs.Warning(app, context, title, message);
                                return 0;
                            })).ConfigureAwait(false);
                        if (!string.IsNullOrWhiteSpace(powerStatusMessage))
                        {
                            app.Invoke(() =>
                            {
                                if (disposed || runningCts != runCts) return;
                                workflow._status = powerStatusMessage + " " +
                                                   context.L("Tui.AbsoluteDestructive.Native.Running");
                                statusLabel.Text = workflow._status;
                                app.LayoutAndDraw();
                            });
                        }

                        var (aborted, failure) = await workflow.ExecutePhasesAsync(
                            context, sanitization, seekService, progress,
                            writeSeries, readSeries, seekSeries, powerStatusMessage, runCts.Token)
                            .ConfigureAwait(false);
                        await workflow.CompleteRunAsync(context, startedAt, sanitization, progress,
                            aborted, failure, prompts, runCts.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        terminalStatus = context.L("Tui.AbsoluteDestructive.Status.Cancelled");
                    }
                }
                catch (Exception ex) when (ex is IOException or InvalidOperationException
                                               or UnauthorizedAccessException or DbUpdateException)
                {
                    terminalStatus = context.L("Tui.AbsoluteDestructive.Status.Failed",
                        PowerSessionGuard.Describe(ex));
                }
                catch (Exception ex)
                {
                    terminalStatus = context.L("Tui.AbsoluteDestructive.Status.Failed",
                        PowerSessionGuard.Describe(ex));
                }
                finally
                {
                    string? restoreWarning = await TuiPowerSession.StopAsync(context, powerSession)
                        .ConfigureAwait(false);
                    if (!string.IsNullOrWhiteSpace(restoreWarning))
                    {
                        terminalStatus = string.IsNullOrWhiteSpace(terminalStatus)
                            ? restoreWarning
                            : terminalStatus + " " + restoreWarning;
                    }
                    app.Invoke(() =>
                    {
                        if (!string.IsNullOrWhiteSpace(terminalStatus))
                            workflow._status = terminalStatus!;
                        FinishRun(runCts);
                    });
                }
            }, CancellationToken.None);
        }

        startButton.Accepted += (_, _) => StartRunAsync();
        stopButton.Accepted += (_, _) => CancelRun();
        resultsButton.Accepted += (_, _) =>
        {
            if (runningCts != null) return;
            if (string.IsNullOrWhiteSpace(workflow._results))
            {
                TuiGuiDialogs.Info(app, context, context.L("Tui.AbsoluteDestructive.Results.Title"),
                    context.L("Tui.AbsoluteDestructive.Native.ResultsUnavailable"));
                return;
            }
            TuiGuiDialogs.Info(app, context, context.L("Tui.AbsoluteDestructive.Results.Title"),
                workflow._results.TrimEnd());
        };
        certificateButton.Accepted += (_, _) =>
        {
            if (runningCts != null) return;
            if (workflow._certificate == null)
            {
                TuiGuiDialogs.Warning(app, context, context.L("Tui.AbsoluteDestructive.Native.Certificate"),
                    context.L("Tui.AbsoluteDestructive.Native.CertificateUnavailable"));
                return;
            }
            StopForNavigation(ScreenIds.Certificate);
        };
        classicButton.Accepted += (_, _) => StopForNavigation(ScreenIds.AbsoluteDestructive);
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

        timerToken = app.AddTimeout(TimeSpan.FromMilliseconds(250), () =>
        {
            if (disposed) return false;
            if (runningCts != null)
                UpdateLive();
            return true;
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

    private static T OnUi<T>(IApplication app, Func<T> action)
    {
        T result = default!;
        Exception? error = null;
        using var done = new ManualResetEventSlim(false);
        app.Invoke(() =>
        {
            try
            {
                result = action();
            }
            catch (Exception ex)
            {
                error = ex;
            }
            finally
            {
                done.Set();
            }
        });
        done.Wait();
        if (error != null)
            ExceptionDispatchInfo.Capture(error).Throw();
        return result;
    }

    private static string Wrap(string text, int width, int maxLines)
    {
        var lines = new List<string>();
        var current = new StringBuilder();
        foreach (string word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (current.Length > 0 && current.Length + 1 + word.Length > width)
            {
                if (lines.Count + 1 >= maxLines)
                {
                    current.Append(' ').Append(word);
                    continue;
                }
                lines.Add(current.ToString());
                current.Clear();
            }
            if (current.Length > 0)
                current.Append(' ');
            current.Append(word);
        }
        if (current.Length > 0)
            lines.Add(TuiFormats.Ellipsis(current.ToString(), width) ?? current.ToString());
        return string.Join(Environment.NewLine, lines.Take(maxLines));
    }
}
