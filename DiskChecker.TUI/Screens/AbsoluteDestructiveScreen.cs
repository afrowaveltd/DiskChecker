using System.Globalization;
using System.Text.Json;
using DiskChecker.Application.Services;
using DiskChecker.Core.Interfaces;
using DiskChecker.Core.Services;
using DiskChecker.TUI.Services;
using Microsoft.Extensions.DependencyInjection;

namespace DiskChecker.TUI.Screens;

/// <summary>
/// Absolute destructive test: two sanitization passes, three seek patterns, SMART
/// tracking before/after, scoring, session persistence and a certificate.
/// Terminal counterpart of the desktop eight phase workflow.
/// </summary>
public sealed class AbsoluteDestructiveScreen : ITuiScreen
{
    private const int PhaseCount = 8;

    internal CoreDriveInfo? _disk;
    internal PhysicalTargetIdentity? _confirmedTarget;
    internal SmartaData? _baseline;
    internal SmartaData? _final;
    internal SanitizationResult? _sanitize1;
    internal SanitizationResult? _sanitize2;
    internal readonly Dictionary<SeekTestType, SeekTestResult> _seeks = new();
    // Bounded source-order telemetry for the common A4 PDF charts.
    internal readonly List<(double Percent, double Speed)> _pass1Write = new();
    internal readonly List<(double Percent, double Speed)> _pass1Read = new();
    internal readonly List<(double Percent, double Speed)> _pass2Write = new();
    internal readonly List<(double Percent, double Speed)> _pass2Read = new();
    internal DiskCertificate? _certificate;
    internal bool _certificatePdfSaved;
    internal string? _certificatePdfWarning;
    internal int? _sessionId;
    internal string _status = "Připraven ke spuštění.";
    internal string _results = string.Empty;
    internal string _grade = "-";
    internal double _score;
    internal int _minTemperature;
    internal int _maxTemperature;

    public string Id => ScreenIds.AbsoluteDestructive;

    public string TitleKey => "Nav.DestructiveTest";

    /// <summary>Cooldown between destructive phases; tests set this to zero.</summary>
    internal TimeSpan Cooldown { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>Seek counts per phase; tests lower them to keep runtime short.</summary>
    internal int FullStrokeSeeks { get; set; } = 800;

    internal int RandomSeeks { get; set; } = 1500;

    internal int SkipSeeks { get; set; } = 1000;

    public async Task<ScreenResult> ShowAsync(TuiContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        _disk = context.Selection.SelectedDisk;
        if (_disk is null)
        {
            context.Dialogs.Warning("Destruktivní test", "Nejprve vyberte disk na obrazovce výběru disků.");
            return ScreenResult.Back();
        }

        await LoadBaselineCoreAsync(context, cancellationToken).ConfigureAwait(false);

        while (true)
        {
            Render(context);
            var choice = context.Io.Choose("Absolutní destruktivní test", BuildActions(context), pageSize: 10);
            switch (choice)
            {
                case "start":
                    await RunAsync(context, cancellationToken).ConfigureAwait(false);
                    break;
                case "results":
                    ShowResults(context);
                    context.Io.Pause();
                    break;
                case "certificate":
                    return NavigateToCertificate(context);
                case "back":
                    return ScreenResult.Back();
                case TuiKeys.MainMenu:
                    return ScreenResult.Menu();
                default:
                    return ScreenResult.Back();
            }
        }
    }

    internal async Task LoadBaselineCoreAsync(TuiContext context, CancellationToken cancellationToken)
    {
        _baseline = null;
        if (_disk is null || !_disk.SupportsSmart)
        {
            return;
        }

        try
        {
            using var scope = context.CreateScope();
            var smartCheck = scope.ServiceProvider.GetRequiredService<SmartCheckService>();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(20));
            _baseline = await smartCheck.GetSmartaDataSnapshotAsync(_disk, timeout.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or InvalidOperationException)
        {
            _baseline = null;
        }
    }

    private IReadOnlyList<TuiChoice> BuildActions(TuiContext context)
    {
        var actions = new List<TuiChoice>
        {
            new("start", "⚠ SPUSTIT absolutní destruktivní test (8 fází)"),
        };

        if (!string.IsNullOrEmpty(_results))
        {
            actions.Add(new TuiChoice("results", "📊 Zobrazit výsledky"));
        }

        if (_certificate is not null)
        {
            actions.Add(new TuiChoice("certificate", "🏅 Zobrazit certifikát"));
        }

        actions.Add(new TuiChoice("back", "↩ Zpět"));
        actions.Add(new TuiChoice(TuiKeys.MainMenu, "☰ " + context.L("Tui.Common.Menu")));
        return actions;
    }

    private void Render(TuiContext context)
    {
        var io = context.Io;
        io.Clear();
        io.Rule("Absolutní destruktivní test");

        if (_disk is null)
        {
            io.Line("[red]Není vybrán žádný disk.[/]");
            return;
        }

        io.Write(ScreenWidgets.KeyValue("Disk", new[]
        {
            ("Model", _disk.Name),
            ("Cesta", _disk.Path),
            ("Kapacita", TuiFormats.Capacity(_disk.TotalSize)),
            ("Systémový disk", _disk.IsSystemDisk ? "ANO" : "ne"),
            ("SMART před testem", FormatSmartSummary(_baseline)),
            ("SMART po testu", FormatSmartSummary(_final)),
            ("Teploty", _minTemperature > 0 ? $"{_minTemperature}–{_maxTemperature} °C" : "-"),
        }));

        io.Write(ScreenWidgets.Notice(
            "Pozor",
            "Test opakovaně přepíše celý disk nulami a změří seek latence. " +
            "Po uložení certifikátu lze volitelně vytvořit oddíl. Data budou nevratně zničena.",
            TuiTheme.Danger,
            "⛔"));

        if (!string.IsNullOrEmpty(_results))
        {
            io.Line($"Známka: {TuiTheme.GradeMarkup(_grade)}   Skóre: {TuiTheme.ScoreMarkup(_score)}");
        }

        io.Line($"[grey]{Markup.Escape(_status)}[/]");
        context.RenderStatusBar();
    }

    private void ShowResults(TuiContext context)
    {
        context.Io.Clear();
        context.Io.Rule("Výsledky absolutního destruktivního testu");
        foreach (string line in _results.Split('\n'))
        {
            context.Io.Line(Markup.Escape(line));
        }
    }

    private ScreenResult NavigateToCertificate(TuiContext context)
    {
        if (_certificate is null)
        {
            context.Dialogs.Warning("Certifikát", "Certifikát zatím není k dispozici.");
            return ScreenResult.Stay();
        }

        context.Selection.SelectedDiskCardId = _certificate.DiskCardId;
        context.Selection.SelectedTestSessionId = _sessionId;
        context.Selection.SelectedCertificateId = _certificate.Id;
        return ScreenResult.Navigate(ScreenIds.Certificate);
    }

    private async Task RunAsync(TuiContext context, CancellationToken cancellationToken)
    {
        if (_disk is null)
        {
            return;
        }

        if (_disk.IsSystemDisk)
        {
            context.Dialogs.Error("Destruktivní test", "Systémový disk nelze testovat destruktivním testem.");
            return;
        }

        // Bind the confirmed workflow to the disk identity shown to the user;
        // every later destructive phase re-enumerates and fails closed on mismatch.
        _confirmedTarget = PhysicalTargetIdentity.Capture(_disk);

        if (!context.Dialogs.Confirm(
                "Potvrzení destruktivního testu",
                $"Test nevratně přepíše disk:\n\n{_disk.Name}\n{_disk.Path}\n{TuiFormats.Capacity(_disk.TotalSize)}\n\n" +
                "Spustit osmifázový destruktivní test?",
                danger: true))
        {
            return;
        }

        var sanitization = context.GetRequiredService<IDiskSanitizationService>();
        var seekService = context.GetRequiredService<SeekTestService>();
        var startedAt = DateTime.UtcNow;

        ResetRunState();
        var progress = CreateRunProgress(context, out _, out var writeSeries, out var readSeries, out var seekSeries);
        progress.ShowChart = context.Io.Width >= 90;

        using var operationScope = context.GetRequiredService<TuiCancellation>().BeginOperation();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(operationScope.Token, cancellationToken);
        using var navigationLock = context.LockNavigation("Probíhá absolutní destruktivní test – navigace je zablokovaná.");

        bool aborted = false;
        string? failure = null;
        IPowerManagementSession? powerSession = null;
        string? powerStatusMessage = null;
        try
        {
            (powerSession, powerStatusMessage) = await TuiPowerSession
                .StartAsync(context, linked.Token).ConfigureAwait(false);

            await context.Io.RunLiveAsync("Absolutní destruktivní test", progress, async state =>
            {
                (aborted, failure) = await ExecutePhasesAsync(
                    context, sanitization, seekService, state, writeSeries, readSeries, seekSeries,
                    powerStatusMessage, linked.Token).ConfigureAwait(false);
            }, cancellationToken).ConfigureAwait(false);

            await CompleteRunAsync(context, startedAt, sanitization, progress, aborted, failure,
                prompts: null, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            string? restoreWarning = await TuiPowerSession.StopAsync(context, powerSession).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(restoreWarning))
            {
                _status = string.IsNullOrWhiteSpace(_status)
                    ? restoreWarning!
                    : _status + " " + restoreWarning;
            }
        }
    }

    internal void ResetRunState()
    {
        _sanitize1 = null;
        _sanitize2 = null;
        _seeks.Clear();
        _pass1Write.Clear();
        _pass1Read.Clear();
        _pass2Write.Clear();
        _pass2Read.Clear();
        _final = null;
        _certificate = null;
        _certificatePdfSaved = false;
        _certificatePdfWarning = null;
        _results = string.Empty;
        _minTemperature = int.MaxValue;
        _maxTemperature = 0;
    }

    internal TuiProgress CreateRunProgress(
        TuiContext context,
        out TuiChart chart,
        out TuiSeries writeSeries,
        out TuiSeries readSeries,
        out TuiSeries seekSeries)
    {
        var progress = new TuiProgress();
        foreach (string phase in new[]
                 {
                     context.L("Tui.AbsoluteDestructive.Phase.Prepare"),
                     context.L("Tui.AbsoluteDestructive.Phase.Sanitize1"),
                     context.L("Tui.AbsoluteDestructive.Phase.SeekFullStroke"),
                     context.L("Tui.AbsoluteDestructive.Phase.SeekRandom"),
                     context.L("Tui.AbsoluteDestructive.Phase.SeekSkip"),
                     context.L("Tui.AbsoluteDestructive.Phase.Sanitize2"),
                     context.L("Tui.AbsoluteDestructive.Phase.Finalize"),
                     context.L("Tui.AbsoluteDestructive.Phase.Partition"),
                 })
        {
            progress.AddPhase(phase);
        }

        chart = new TuiChart { MinX = 0, MaxX = 100, XSuffix = " %", YFormat = "F0" };
        writeSeries = chart.AddSeries(context.L("Tui.AbsoluteDestructive.Series.Write"), TuiTheme.WriteSeries);
        readSeries = chart.AddSeries(context.L("Tui.AbsoluteDestructive.Series.Read"), TuiTheme.ReadSeries);
        seekSeries = chart.AddSeries(context.L("Tui.AbsoluteDestructive.Series.Seek"), TuiTheme.Accent);
        progress.Chart = chart;
        return progress;
    }

    internal async Task<(bool Aborted, string? Failure)> ExecutePhasesAsync(
        TuiContext context,
        IDiskSanitizationService sanitization,
        SeekTestService seekService,
        TuiProgress state,
        TuiSeries writeSeries,
        TuiSeries readSeries,
        TuiSeries seekSeries,
        string? powerStatusMessage,
        CancellationToken linkedToken)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(powerStatusMessage))
                state.AddLog(powerStatusMessage!);
            // Phase 0 – preparation
            state.Phase = context.L("Tui.AbsoluteDestructive.Detail.ReadingSmart");
            state.SetPhaseState(0, TuiPhaseState.Running, context.L("Tui.AbsoluteDestructive.Detail.ReadingSmart"));
            await LoadBaselineCoreAsync(context, linkedToken).ConfigureAwait(false);
            UpdateTemperature(state, _baseline?.Temperature);
            state.SetPhaseState(0, TuiPhaseState.Completed, context.L("Tui.AbsoluteDestructive.Detail.Ready"));
            state.Percent = 100d / PhaseCount;

            // Phase 1 – sanitization #1
            await RunSanitizationPhaseAsync(context, sanitization, state, 1, writeSeries, readSeries, linkedToken)
                .ConfigureAwait(false);
            await CooldownAsync(context, state, linkedToken).ConfigureAwait(false);

            // Phases 2-4 – seek patterns
            await RunSeekPhaseAsync(context, seekService, state, SeekTestType.FullStroke, 2, FullStrokeSeeks, seekSeries, linkedToken)
                .ConfigureAwait(false);
            await CooldownAsync(context, state, linkedToken).ConfigureAwait(false);
            await RunSeekPhaseAsync(context, seekService, state, SeekTestType.Random, 3, RandomSeeks, seekSeries, linkedToken)
                .ConfigureAwait(false);
            await CooldownAsync(context, state, linkedToken).ConfigureAwait(false);
            await RunSeekPhaseAsync(context, seekService, state, SeekTestType.Skip, 4, SkipSeeks, seekSeries, linkedToken)
                .ConfigureAwait(false);
            await CooldownAsync(context, state, linkedToken).ConfigureAwait(false);

            // Phase 5 – sanitization #2
            await RunSanitizationPhaseAsync(context, sanitization, state, 5, writeSeries, readSeries, linkedToken)
                .ConfigureAwait(false);

            // Phase 6 – finalisation
            state.Phase = context.L("Tui.AbsoluteDestructive.Detail.BuildingResults");
            state.SetPhaseState(6, TuiPhaseState.Running, context.L("Tui.AbsoluteDestructive.Detail.BuildingResults"));
            await CaptureFinalSmartAsync(context, linkedToken).ConfigureAwait(false);
            state.SetPhaseState(6, TuiPhaseState.Completed, context.L("Tui.AbsoluteDestructive.Detail.ResultsReady"));

            // Partitioning is not part of the test: ask only after
            // the certificate has been saved, outside this live operation.
            state.Phase = context.L("Tui.AbsoluteDestructive.Phase.Partition");
            state.SetPhaseState(7, TuiPhaseState.Skipped, context.L("Tui.AbsoluteDestructive.Detail.PartitionOptional"));
            state.Percent = 100;
            return (false, null);
        }
        catch (OperationCanceledException)
        {
            state.AddLog(context.L("Tui.AbsoluteDestructive.Log.Cancelled"));
            return (true, null);
        }
        catch (Exception ex)
        {
            var isUsb = _disk?.BusType == CoreBusType.Usb;
            string failure = TuiDiskFailureText.AppendAdvice(
                context,
                DiskChecker.Core.Services.PowerSessionGuard.Describe(ex),
                DiskFailureClassifier.Classify(ex, isUsb).AdviceKey);
            state.AddLog(context.L("Tui.AbsoluteDestructive.Log.Error", failure));
            return (true, failure);
        }
    }

    internal async Task CompleteRunAsync(
        TuiContext context,
        DateTime startedAt,
        IDiskSanitizationService sanitization,
        TuiProgress progress,
        bool aborted,
        string? failure,
        TuiPartitionPrompts? prompts,
        CancellationToken cancellationToken)
    {
        if (!aborted)
        {
            await FinalizeAsync(context, startedAt, cancellationToken).ConfigureAwait(false);
            if (_certificate != null && _certificatePdfSaved && _disk != null)
            {
                var expectedIdentity = PhysicalTargetIdentity.Capture(_disk);
                var prepared = await PostTestPartitionPreparation.OfferAsync(
                    context, sanitization, _disk.Path, _disk.Name, cancellationToken,
                    DiskChecker.Core.Models.SanitizationTargetIdentity.FromDrive(_disk),
                    (devicePath, ct) => context.UseScopedAsync(provider => new PhysicalTargetGuard(
                        provider.GetRequiredService<IDiskDetectionService>(),
                        provider.GetRequiredService<ISettingsService>(),
                        provider.GetService<ISmartaProvider>()).VerifyAsync(expectedIdentity, devicePath, ct)),
                    prompts).ConfigureAwait(false);
                if (prepared == null)
                {
                    progress.SetPhaseState(7, TuiPhaseState.Skipped, context.L("Tui.AbsoluteDestructive.Detail.Skipped"));
                }
                else if (prepared.Success)
                {
                    progress.SetPhaseState(7, TuiPhaseState.Completed, prepared.FileSystem ?? "GPT");
                    _status += " " + context.L("Tui.AbsoluteDestructive.Status.PartitionDone", prepared.FileSystem ?? "GPT");
                }
                else
                {
                    progress.SetPhaseState(7, TuiPhaseState.Failed, prepared.ErrorMessage ?? "selhalo");
                    _status += " " + context.L("Tui.AbsoluteDestructive.Status.PartitionFailed", prepared.ErrorMessage ?? string.Empty);
                }
            }
        }
        else
        {
            _status = failure is null
                ? context.L("Tui.AbsoluteDestructive.Status.Cancelled")
                : context.L("Tui.AbsoluteDestructive.Status.Failed", failure);
        }
    }
    internal Task VerifyTargetAsync(TuiContext context, CancellationToken ct)
    {
        var expected = _confirmedTarget ?? throw new InvalidOperationException("Destructive target identity has not been confirmed.");
        var path = _disk?.Path ?? throw new InvalidOperationException("Destructive target is unavailable.");
        return context.UseScopedAsync(provider => new PhysicalTargetGuard(
            provider.GetRequiredService<IDiskDetectionService>(),
            provider.GetRequiredService<ISettingsService>(),
            provider.GetService<ISmartaProvider>()).VerifyAsync(expected, path, ct));
    }

    internal async Task RunSanitizationPhaseAsync(
        TuiContext context,
        IDiskSanitizationService sanitization,
        TuiProgress state,
        int phaseIndex,
        TuiSeries writeSeries,
        TuiSeries readSeries,
        CancellationToken cancellationToken)
    {
        if (_disk is null)
        {
            return;
        }

        state.Phase = context.L("Tui.AbsoluteDestructive.Detail.WriteVerify");
        state.SetPhaseState(phaseIndex, TuiPhaseState.Running,
            context.L("Tui.AbsoluteDestructive.Detail.WriteVerify"));
        double phaseBase = phaseIndex * 100d / PhaseCount;
        double phaseSpan = 100d / PhaseCount;

        bool finished = false;
        var reporter = new Progress<SanitizationProgress>(update =>
        {
            if (Volatile.Read(ref finished))
            {
                return;
            }

            if (update.RecoveryState != SanitizationRecoveryState.None)
            {
                state.Phase = context.L("DestructiveTest.Recovery." + update.RecoveryState);
                state.EtaText = "—";
                return;
            }
            state.Percent = Math.Min(99, phaseBase + (update.ProgressPercent / 100d * phaseSpan));
            state.Phase = update.Phase;
            state.SpeedText = TuiFormats.Speed(update.CurrentSpeedMBps);
            state.Errors = update.Errors;
            if (update.EstimatedTimeRemaining is { } remaining)
            {
                state.EtaText = TuiFormats.Eta(remaining);
            }

            if (update.TotalElapsed is { } elapsed)
            {
                state.ElapsedText = TuiFormats.Duration(elapsed);
            }

            if (update.CurrentSpeedMBps > 0)
            {
                var series = update.IsReadVerifyPhase ? readSeries : writeSeries;
                series.Add(update.ProgressPercent, Math.Min(update.CurrentSpeedMBps, 2000));

                var samples = phaseIndex == 1
                    ? update.IsReadVerifyPhase ? _pass1Read : _pass1Write
                    : update.IsReadVerifyPhase ? _pass2Read : _pass2Write;
                // Preserve the whole 0–100% range, not just the first few
                // callbacks of a long multi-hour test.
                lock (samples)
                {
                    if (samples.Count == 0 || update.ProgressPercent - samples[^1].Percent >= 0.5)
                        samples.Add((update.ProgressPercent, update.CurrentSpeedMBps));
                }
            }
        });

        try
        {
            await VerifyTargetAsync(context, cancellationToken).ConfigureAwait(false);
            var result = await Task.Run(
                () => sanitization.SanitizeDiskAsync(
                    _disk.Path,
                    _disk.TotalSize,
                    createPartition: false,
                    format: false,
                    volumeLabel: string.Empty,
                    progress: reporter,
                    cancellationToken,
                    DiskChecker.Core.Models.SanitizationTargetIdentity.FromDrive(_disk)),
                cancellationToken).ConfigureAwait(false);

            Volatile.Write(ref finished, true);
            cancellationToken.ThrowIfCancellationRequested();
            if (phaseIndex == 1)
            {
                _sanitize1 = result;
            }
            else
            {
                _sanitize2 = result;
            }

            state.SetPhaseState(phaseIndex,
                result.Success ? TuiPhaseState.Completed : TuiPhaseState.Failed,
                context.L("Tui.AbsoluteDestructive.Detail.SanitizeDone",
                    TuiFormats.SpeedNoUnit(result.WriteSpeedMBps),
                    TuiFormats.SpeedNoUnit(result.ReadSpeedMBps),
                    result.ErrorsDetected));

            if (!result.Success)
            {
                string message = context.L("Tui.AbsoluteDestructive.Detail.SanitizeFailed");
                var diagnosis = TuiDiskFailureText.DiagnoseSanitization(result, _disk?.BusType == CoreBusType.Usb);
                if (diagnosis is not null)
                {
                    message = TuiDiskFailureText.AppendAdvice(context, message, diagnosis.AdviceKey);
                }
                throw new IOException(message);
            }
        }
        catch (OperationCanceledException)
        {
            state.SetPhaseState(phaseIndex, TuiPhaseState.Failed,
                context.L("Tui.AbsoluteDestructive.Detail.Aborted"));
            throw;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            state.SetPhaseState(phaseIndex, TuiPhaseState.Failed, ex.Message);
            throw;
        }
    }

    internal async Task RunSeekPhaseAsync(
        TuiContext context,
        SeekTestService seekService,
        TuiProgress state,
        SeekTestType type,
        int phaseIndex,
        int seekCount,
        TuiSeries series,
        CancellationToken cancellationToken)
    {
        if (_disk is null)
        {
            return;
        }

        await VerifyTargetAsync(context, cancellationToken).ConfigureAwait(false);
        state.Phase = context.L(SeekPhaseKey(type));
        state.SetPhaseState(phaseIndex, TuiPhaseState.Running,
            context.L("Tui.AbsoluteDestructive.Detail.SeekStarting",
                context.L(SeekPhaseKey(type))));
        double phaseBase = phaseIndex * 100d / PhaseCount;
        double phaseSpan = 100d / PhaseCount;

        var request = new SeekTestRequest
        {
            Drive = _disk,
            TestType = type,
            SeekCount = seekCount,
            SkipSegments = 1000,
            BlockSizeBytes = 4096,
            TimeoutSeconds = Math.Max(60, seekCount / 10 + 30),
        };

        try
        {
            var result = await seekService.RunAsync(request, update =>
            {
                state.Percent = Math.Min(99, phaseBase + (update.PercentComplete / 100d * phaseSpan));
                state.SpeedText = TuiFormats.Latency(update.CurrentAverageLatencyMs);
                state.Detail = context.L("Tui.AbsoluteDestructive.Detail.SeekProgress",
                    update.SeeksCompleted, update.TotalSeeks);
                if (update.LatestSample is { HasError: false } sample)
                {
                    series.Add(update.SeeksCompleted, sample.LatencyMs);
                }
            }, cancellationToken).ConfigureAwait(false);

            if (!result.IsCompleted || result.WasAborted)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    state.SetPhaseState(phaseIndex, TuiPhaseState.Failed,
                        context.L("Tui.AbsoluteDestructive.Detail.Aborted"));
                }
                cancellationToken.ThrowIfCancellationRequested();

                string failureMessage = context.L(
                    "Tui.AbsoluteDestructive.Detail.SeekFailed", result.Notes ?? string.Empty);
                failureMessage = TuiDiskFailureText.AppendAdvice(context, failureMessage, result.FailureAdviceKey);
                state.SetPhaseState(phaseIndex, TuiPhaseState.Failed, failureMessage);
                throw new IOException(failureMessage);
            }

            _seeks[type] = result;
            UpdateTemperature(state, result.SmartaData?.Temperature);
            state.SetPhaseState(phaseIndex, TuiPhaseState.Completed,
                context.L("Tui.AbsoluteDestructive.Detail.SeekDone",
                    result.AverageLatencyMs.ToString("F2", CultureInfo.InvariantCulture),
                    result.P95LatencyMs.ToString("F2", CultureInfo.InvariantCulture),
                    result.Samples.Count));
        }
        catch (OperationCanceledException)
        {
            state.SetPhaseState(phaseIndex, TuiPhaseState.Failed,
                context.L("Tui.AbsoluteDestructive.Detail.Aborted"));
            throw;
        }
    }

    internal async Task CooldownAsync(TuiContext context, TuiProgress state, CancellationToken cancellationToken)
    {
        if (Cooldown <= TimeSpan.Zero)
        {
            return;
        }

        var remaining = Cooldown;
        while (remaining > TimeSpan.Zero)
        {
            state.Detail = context.L("Tui.AbsoluteDestructive.Detail.Cooldown", (int)remaining.TotalSeconds);
            var step = TimeSpan.FromMilliseconds(500);
            await Task.Delay(step < remaining ? step : remaining, cancellationToken).ConfigureAwait(false);
            remaining -= step;
        }

        state.Detail = string.Empty;
    }

    internal void UpdateTemperature(TuiProgress state, int? temperature)
    {
        if (temperature is not > 0)
        {
            return;
        }

        _minTemperature = Math.Min(_minTemperature == int.MaxValue ? temperature.Value : _minTemperature, temperature.Value);
        _maxTemperature = Math.Max(_maxTemperature, temperature.Value);
        state.TemperatureText = $"{temperature.Value}°C (min {_minTemperature}, max {_maxTemperature})";
    }

    internal async Task CaptureFinalSmartAsync(TuiContext context, CancellationToken cancellationToken)
    {
        _final = null;
        if (_disk is null || !_disk.SupportsSmart)
        {
            return;
        }

        try
        {
            using var scope = context.CreateScope();
            var smartCheck = scope.ServiceProvider.GetRequiredService<SmartCheckService>();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(20));
            _final = await smartCheck.GetSmartaDataSnapshotAsync(_disk, timeout.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or InvalidOperationException)
        {
            _final = null;
        }
    }

    internal async Task FinalizeAsync(TuiContext context, DateTime startedAt, CancellationToken cancellationToken)
    {
        if (_disk is null)
        {
            return;
        }

        var smart = _final ?? _baseline;
        var totalErrors = (_sanitize1?.ErrorsDetected ?? 0) + (_sanitize2?.ErrorsDetected ?? 0)
                          + _seeks.Values.Sum(result => result.ErrorCount);
        double score = ComputeScore(smart);
        _score = score;
        _grade = TuiFormats.GradeFromScore(score);
        _results = BuildResults(context, startedAt);

        try
        {
            using var scope = context.CreateScope();
            var cardService = scope.ServiceProvider.GetRequiredService<DiskCardTestService>();
            var repository = scope.ServiceProvider.GetRequiredService<IDiskCardRepository>();
            var certificateGenerator = scope.ServiceProvider.GetRequiredService<ICertificateGenerator>();

            var card = await cardService.GetOrCreateCardAsync(_disk, smart, cancellationToken).ConfigureAwait(false);
            var session = new TestSession
            {
                DiskCardId = card.Id,
                SessionId = Guid.NewGuid(),
                TestType = TestType.AbsoluteDestructive,
                StartedAt = startedAt,
                CompletedAt = DateTime.UtcNow,
                Duration = DateTime.UtcNow - startedAt,
                Status = TestStatus.Completed,
                IsDestructive = true,
                WasLocked = _disk.IsSystemDisk,
                Result = totalErrors > 0 ? TestResult.Fail : TestResult.Pass,
                WriteErrors = (_sanitize1?.ErrorsDetected ?? 0) + (_sanitize2?.ErrorsDetected ?? 0),
                VerificationErrors = _seeks.Values.Sum(result => result.ErrorCount),
                Grade = _grade,
                Score = (int)Math.Round(score),
                HealthAssessment = MapHealthAssessment(smart),
                Notes = BuildNotes(smart),
                SmartBefore = _baseline,
                SmartAfter = _final,
                AverageWriteSpeedMBps = _sanitize2?.WriteSpeedMBps ?? _sanitize1?.WriteSpeedMBps ?? 0,
                AverageReadSpeedMBps = _sanitize2?.ReadSpeedMBps ?? _sanitize1?.ReadSpeedMBps ?? 0,
                SeekResultsJson = JsonSerializer.Serialize(_seeks),
                Sanitize1ResultJson = _sanitize1 is null ? null : JsonSerializer.Serialize(_sanitize1),
                Sanitize2ResultJson = _sanitize2 is null ? null : JsonSerializer.Serialize(_sanitize2),
                StartTemperature = _baseline?.Temperature,
                MaxTemperature = _maxTemperature > 0 ? _maxTemperature : null,
                AverageTemperature = _minTemperature > 0 && _maxTemperature > 0 ? (_minTemperature + _maxTemperature) / 2.0 : null,
            };

            session = await repository.CreateTestSessionAsync(session).ConfigureAwait(false);

            var certificate = await certificateGenerator.GenerateCertificateAsync(session, card).ConfigureAwait(false);
            certificate.CertificateNumber = $"DEST-{DateTime.UtcNow:yyyyMMdd}-{Guid.NewGuid():N}"[..24];
            certificate.Grade = _grade;
            certificate.Score = score;
            certificate.TestType = "Absolutní destruktivní test";
            certificate.TestDuration = session.Duration;
            certificate.ErrorCount = totalErrors;
            certificate.SanitizationPerformed = true;
            certificate.SanitizationMethod = "Zero-fill + verify (2×)";
            certificate.DataVerified = _sanitize1?.Success == true
                && _sanitize2?.Success == true && totalErrors == 0;
            certificate.TemperatureRange = _maxTemperature > 0 ? $"{_minTemperature}-{_maxTemperature}°C" : "-";
            certificate.Recommended = score >= 70 && totalErrors == 0;
            certificate.Notes = BuildNotes(smart);
            var seekLatencies = _seeks.Values.SelectMany(result => result.Samples)
                .Where(sample => !sample.HasError && double.IsFinite(sample.LatencyMs) && sample.LatencyMs >= 0)
                .Select(sample => sample.LatencyMs)
                .ToArray();
            certificate.SeekTotalCount = seekLatencies.Length;
            if (seekLatencies.Length > 0)
            {
                var ordered = seekLatencies.OrderBy(v => v).ToArray();
                certificate.SeekAvgLatencyMs = seekLatencies.Average();
                certificate.SeekMinLatencyMs = ordered[0];
                certificate.SeekMaxLatencyMs = ordered[^1];
                certificate.SeekP95LatencyMs = ordered[(int)Math.Ceiling(ordered.Length * 0.95) - 1];
                certificate.SeekP99LatencyMs = ordered[(int)Math.Ceiling(ordered.Length * 0.99) - 1];
                certificate.SeekLatencyPoints = Downsample(seekLatencies, 200);
            }
            certificate.SeekErrorCount = _seeks.Values.Sum(result => result.ErrorCount);
            certificate.SeekTestSummary = string.Join(" | ", _seeks.Select(pair => $"{pair.Key}: {pair.Value.AverageLatencyMs:F2} ms"));
            certificate.Sanitize1AvgWriteMBps = _sanitize1?.WriteSpeedMBps;
            certificate.Sanitize1AvgReadMBps = _sanitize1?.ReadSpeedMBps;
            certificate.Sanitize2AvgWriteMBps = _sanitize2?.WriteSpeedMBps;
            certificate.Sanitize2AvgReadMBps = _sanitize2?.ReadSpeedMBps;
            certificate.AvgWriteSpeed = _sanitize2?.WriteSpeedMBps ?? _sanitize1?.WriteSpeedMBps ?? 0;
            certificate.AvgReadSpeed = _sanitize2?.ReadSpeedMBps ?? _sanitize1?.ReadSpeedMBps ?? 0;
            certificate.Sanitize1WritePoints = _pass1Write.Select(p => p.Speed).ToList();
            certificate.Sanitize1ReadPoints = _pass1Read.Select(p => p.Speed).ToList();
            certificate.Sanitize2WritePoints = _pass2Write.Select(p => p.Speed).ToList();
            certificate.Sanitize2ReadPoints = _pass2Read.Select(p => p.Speed).ToList();
            certificate.WriteProfilePoints = certificate.Sanitize2WritePoints.Count > 0
                ? certificate.Sanitize2WritePoints : certificate.Sanitize1WritePoints;
            certificate.ReadProfilePoints = certificate.Sanitize2ReadPoints.Count > 0
                ? certificate.Sanitize2ReadPoints : certificate.Sanitize1ReadPoints;

            certificate = await repository.CreateCertificateAsync(certificate).ConfigureAwait(false);

            _certificate = certificate;
            _sessionId = session.Id;
            context.Selection.SelectedDiskCardId = card.Id;
            context.Selection.SelectedTestSessionId = session.Id;
            context.Selection.SelectedCertificateId = certificate.Id;

            _status = context.L("Tui.AbsoluteDestructive.Status.Completed",
                _grade, score.ToString("F0", CultureInfo.InvariantCulture), certificate.CertificateNumber);
            try
            {
                var pdfPath = await certificateGenerator.GeneratePdfAsync(certificate).ConfigureAwait(false);
                _certificatePdfSaved = File.Exists(pdfPath);
                if (!_certificatePdfSaved)
                    _certificatePdfWarning = context.L("Tui.AbsoluteDestructive.Results.PdfMissing");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                _certificatePdfWarning = ex.Message;
            }
            if (!string.IsNullOrWhiteSpace(_certificatePdfWarning))
            {
                _status += " " + context.L("Tui.AbsoluteDestructive.Status.PdfFailed", _certificatePdfWarning!);
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or Microsoft.EntityFrameworkCore.DbUpdateException)
        {
            _status = context.L("Tui.AbsoluteDestructive.Status.SaveFailed", ex.Message);
        }
    }

    private static List<double> Downsample(IReadOnlyList<double> values, int maximum)
    {
        if (values.Count <= maximum)
            return values.ToList();

        var selected = new List<double>(maximum);
        for (int i = 0; i < maximum; i++)
        {
            int index = (int)((long)i * (values.Count - 1) / (maximum - 1));
            selected.Add(values[index]);
        }
        return selected;
    }

    private double ComputeScore(SmartaData? smart) =>
        DiskChecker.Core.Scoring.AbsoluteDestructiveScoring.CalculateScore(
            _sanitize1, _sanitize2, _seeks.Values, smart);

    internal string BuildResults(TuiContext context, DateTime startedAt)
    {
        var builder = new System.Text.StringBuilder();
        builder.AppendLine("=== " + context.L("Tui.AbsoluteDestructive.Results.Title") + " ===");
        builder.AppendLine();
        if (_sanitize1 is not null && _sanitize2 is not null)
        {
            builder.AppendLine(context.L("Tui.AbsoluteDestructive.Results.SanitizeLine", "1",
                _sanitize1.WriteSpeedMBps.ToString("F1", CultureInfo.InvariantCulture),
                _sanitize1.ReadSpeedMBps.ToString("F1", CultureInfo.InvariantCulture),
                _sanitize1.ErrorsDetected));
            builder.AppendLine(context.L("Tui.AbsoluteDestructive.Results.SanitizeLine", "2",
                _sanitize2.WriteSpeedMBps.ToString("F1", CultureInfo.InvariantCulture),
                _sanitize2.ReadSpeedMBps.ToString("F1", CultureInfo.InvariantCulture),
                _sanitize2.ErrorsDetected));
            builder.AppendLine();
        }

        foreach (var pair in _seeks)
        {
            builder.AppendLine(context.L("Tui.AbsoluteDestructive.Results.SeekLine",
                context.L(SeekPhaseKey(pair.Key)),
                pair.Value.AverageLatencyMs.ToString("F2", CultureInfo.InvariantCulture),
                pair.Value.P95LatencyMs.ToString("F2", CultureInfo.InvariantCulture),
                pair.Value.ErrorCount));
        }

        builder.AppendLine();
        builder.AppendLine(_minTemperature > 0
            ? context.L("Tui.AbsoluteDestructive.Results.TemperatureLine", _minTemperature, _maxTemperature)
            : context.L("Tui.AbsoluteDestructive.Results.TemperatureNA"));
        builder.AppendLine(context.L("Tui.AbsoluteDestructive.Results.SmartDelta", BuildSmartDelta(context)));
        builder.AppendLine(context.L("Tui.AbsoluteDestructive.Results.TotalTime",
            TuiFormats.Duration(DateTime.UtcNow - startedAt)));
        builder.AppendLine(context.L("Tui.AbsoluteDestructive.Results.GradeLine",
            _grade, _score.ToString("F0", CultureInfo.InvariantCulture)));
        return builder.ToString();
    }

    private static string SeekPhaseKey(SeekTestType type) => type switch
    {
        SeekTestType.FullStroke => "Tui.AbsoluteDestructive.Phase.SeekFullStroke",
        SeekTestType.Random => "Tui.AbsoluteDestructive.Phase.SeekRandom",
        _ => "Tui.AbsoluteDestructive.Phase.SeekSkip"
    };

    internal string BuildSmartDelta(TuiContext context)
    {
        if (_baseline is null && _final is null)
        {
            return context.L("Tui.AbsoluteDestructive.SmartDelta.Unavailable");
        }

        var parts = new List<string>();
        Add(context.L("Tui.AbsoluteDestructive.SmartDelta.Reallocated"),
            _baseline?.ReallocatedSectorCount, _final?.ReallocatedSectorCount, parts);
        Add(context.L("Tui.AbsoluteDestructive.SmartDelta.Pending"),
            _baseline?.PendingSectorCount, _final?.PendingSectorCount, parts);
        Add(context.L("Tui.AbsoluteDestructive.SmartDelta.Uncorrectable"),
            _baseline?.UncorrectableErrorCount, _final?.UncorrectableErrorCount, parts);
        Add(context.L("Tui.AbsoluteDestructive.SmartDelta.Temperature"),
            _baseline?.Temperature, _final?.Temperature, parts);
        return parts.Count == 0 ? context.L("Tui.AbsoluteDestructive.SmartDelta.None") : string.Join(" | ", parts);

        static void Add(string label, int? before, int? after, List<string> parts)
        {
            if (before is null && after is null)
            {
                return;
            }

            parts.Add($"{label}: {before?.ToString(CultureInfo.InvariantCulture) ?? "?"}→{after?.ToString(CultureInfo.InvariantCulture) ?? "?"}");
        }
    }

    private static string BuildNotes(SmartaData? smart)
    {
        var notes = new List<string> { "Absolutní destruktivní test: 2× sanitizace, 3× seek, SMART před/po." };
        if (smart is { IsFailing: true })
        {
            notes.Add("SMART hlásí selhání disku.");
        }

        if (smart?.ReallocatedSectorCount is > 0)
        {
            notes.Add("Realokované sektory: " + smart.ReallocatedSectorCount.Value);
        }

        if (smart?.PendingSectorCount is > 0)
        {
            notes.Add("Čekající sektory: " + smart.PendingSectorCount.Value);
        }

        return string.Join("; ", notes);
    }

    private static HealthAssessment MapHealthAssessment(SmartaData? smart)
    {
        if (smart is null)
        {
            return HealthAssessment.Unknown;
        }

        if ((smart.ReallocatedSectorCount ?? 0) > 50 || (smart.PendingSectorCount ?? 0) > 10 || smart.IsFailing)
        {
            return HealthAssessment.Critical;
        }

        if ((smart.ReallocatedSectorCount ?? 0) > 10 || (smart.PendingSectorCount ?? 0) > 0)
        {
            return HealthAssessment.Fair;
        }

        return (smart.ReallocatedSectorCount ?? 0) > 0 ? HealthAssessment.Good : HealthAssessment.Excellent;
    }

    private static string FormatSmartSummary(SmartaData? smart) =>
        smart is null
            ? "nedostupný"
            : $"POH={smart.PowerOnHours?.ToString(CultureInfo.InvariantCulture) ?? "-"}h | " +
              $"Realloc={smart.ReallocatedSectorCount?.ToString(CultureInfo.InvariantCulture) ?? "-"} | " +
              $"Pending={smart.PendingSectorCount?.ToString(CultureInfo.InvariantCulture) ?? "-"} | " +
              $"Temp={smart.Temperature?.ToString(CultureInfo.InvariantCulture) ?? "-"}°C";
}
