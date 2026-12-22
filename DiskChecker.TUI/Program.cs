using System.Text;
using DiskChecker.Core.Services;
using DiskChecker.TUI.App;
using DiskChecker.TUI.Screens;
using DiskChecker.TUI.Services;
using Microsoft.Extensions.DependencyInjection;

namespace DiskChecker.TUI;

/// <summary>
/// DiskChecker terminal front end. It shares the domain, application and
/// infrastructure layers with the desktop build, so detection, SMART analysis,
/// surface/seek tests, destructive tests, certificates and history behave the
/// same way in both front ends.
/// </summary>
public static class Program
{
    public static int Main(string[] args)
    {
        var options = TuiOptions.Parse(args);
        if (options.ShowHelp)
        {
            Console.WriteLine(TuiOptions.HelpText);
            return 0;
        }

        if (options.ShowVersion)
        {
            Console.WriteLine($"DiskChecker {typeof(Program).Assembly.GetName().Version}");
            return 0;
        }

        // Keep ownership on this synchronous entry thread for the entire async shell.
        SingleInstanceGuard? instance;
        try { instance = SingleInstanceGuard.TryAcquire(); }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Threading.WaitHandleCannotBeOpenedException)
        {
            Console.Error.WriteLine("DiskChecker cannot acquire its machine-wide lock: " + ex.Message);
            return 1;
        }
        using (instance)
        {
            if (instance == null)
            {
                Console.Error.WriteLine("DiskChecker is already running. / DiskChecker je již spuštěn.");
                return 1;
            }
            return RunAsync(options).GetAwaiter().GetResult();
        }
    }

    private static async Task<int> RunAsync(TuiOptions options)
    {
        try
        {
            Console.OutputEncoding = Encoding.UTF8;
        }
        catch (IOException)
        {
            // Terminals without a configurable encoding still render ASCII fine.
        }

        try
        {
            Console.Title = "DiskChecker";
        }
        catch (Exception ex) when (ex is IOException or PlatformNotSupportedException or InvalidOperationException)
        {
            // Window title is cosmetic and not available everywhere.
        }

        var locale = new TuiLocaleService();
        // The terminal console must capture the real stdout before the platform
        // providers start writing their own diagnostics to Console.Out.
        var io = new TuiIo();
        SilenceLibraryConsoleOutput();
        using var provider = TuiHost.BuildServices(options, io, locale);

        var settingsLanguage = ResolvePersistedLanguage(provider);
        locale.SetLocale(options.Language ?? settingsLanguage ?? "cs");
        ApplyPersistedTheme(provider);

        var cancellation = provider.GetRequiredService<TuiCancellation>();
        Console.CancelKeyPress += (_, eventArgs) =>
        {
            eventArgs.Cancel = true;
            cancellation.HandleInterrupt();
        };

        try
        {
            TuiHost.InitializeDatabase(provider);
        }
        catch (Exception ex)
        {
            io.Line($"[red]Databázi se nepodařilo připravit: {Spectre.Console.Markup.Escape(ex.Message)}[/]");
            return 2;
        }

        var context = provider.GetRequiredService<TuiContext>();
        var shell = new TuiShell(provider, context, cancellation);

        // Interactive default: modern Terminal.Gui dashboard backed by real detected disks.
        // Scripted/redirected runs and explicit --screen/--classic stay on the legacy shell.
        if (options.StartScreen == null && !options.ClassicUi && io.IsInteractive)
        {
            try
            {
                while (true)
                {
                    var target = await TuiGuiDashboard.RunAsync(context, cancellation.AppToken).ConfigureAwait(false);
                    if (target == null || cancellation.AppToken.IsCancellationRequested)
                        return 0;

                    if (target == ScreenIds.About)
                    {
                        await TuiGuiAbout.RunAsync(context, cancellation.AppToken).ConfigureAwait(false);
                        continue;
                    }

                    if (target == ScreenIds.DiskSelection)
                    {
                        var diskSelectionAction = await TuiGuiDiskSelection.RunAsync(context, cancellation.AppToken)
                            .ConfigureAwait(false);
                        if (diskSelectionAction == null)
                            continue;
                        target = diskSelectionAction;
                    }

                    if (target == ScreenIds.SmartCheck)
                    {
                        var smartAction = await TuiGuiSmartOverview.RunAsync(context, cancellation.AppToken)
                            .ConfigureAwait(false);
                        if (smartAction == null)
                            continue;
                        target = smartAction;
                    }

                    if (target == ScreenIds.Settings)
                    {
                        var settingsAction = await TuiGuiSettings.RunAsync(context, cancellation.AppToken)
                            .ConfigureAwait(false);
                        if (settingsAction == null)
                            continue;
                        target = settingsAction;
                    }

                    if (target == ScreenIds.Report)
                    {
                        var reportAction = await TuiGuiReports.RunAsync(context, cancellation.AppToken)
                            .ConfigureAwait(false);
                        if (reportAction == null)
                            continue;
                        target = reportAction;
                    }

                    if (target == ScreenIds.SeekTest)
                    {
                        var seekAction = await TuiGuiSeek.RunAsync(context, cancellation.AppToken)
                            .ConfigureAwait(false);
                        if (seekAction == null)
                            continue;
                        target = seekAction;
                    }

                    if (target == ScreenIds.SurfaceTest)
                    {
                        var surfaceAction = await TuiGuiSurface.RunAsync(context, cancellation.AppToken)
                            .ConfigureAwait(false);
                        if (surfaceAction == null)
                            continue;
                        target = surfaceAction;
                    }

                    if (target == ScreenIds.AbsoluteDestructive)
                    {
                        var destructiveAction = await TuiGuiAbsoluteDestructive.RunAsync(context, cancellation.AppToken)
                            .ConfigureAwait(false);
                        if (destructiveAction == null)
                            continue;
                        target = destructiveAction;
                    }

                    if (target == ScreenIds.Certificates)
                    {
                        var certificateAction = await TuiGuiCertificates.RunAsync(context, cancellation.AppToken)
                            .ConfigureAwait(false);
                        if (certificateAction == null)
                            continue;
                        target = certificateAction;
                    }

                    if (target == ScreenIds.DiskCards)
                    {
                        var cardsAction = await TuiGuiCards.RunAsync(context, cancellation.AppToken)
                            .ConfigureAwait(false);
                        if (cardsAction == null)
                            continue;
                        target = cardsAction;
                    }

                    if (target == ScreenIds.History)
                    {
                        var historyAction = await TuiGuiHistory.RunAsync(context, cancellation.AppToken)
                            .ConfigureAwait(false);
                        if (historyAction == null)
                            continue;
                        target = historyAction;
                    }

                    if (target == ScreenIds.Restore)
                    {
                        var restoreAction = await TuiGuiRestore.RunAsync(context, cancellation.AppToken)
                            .ConfigureAwait(false);
                        if (restoreAction == null)
                            continue;
                        target = restoreAction;
                    }

                    if (target == ScreenIds.Comparison)
                    {
                        var comparisonAction = await TuiGuiComparison.RunAsync(context, cancellation.AppToken)
                            .ConfigureAwait(false);
                        if (comparisonAction == null)
                            continue;
                        target = comparisonAction;
                    }

                    if (target == ScreenIds.Analysis)
                    {
                        var analysisAction = await TuiGuiAnalysis.RunAsync(context, cancellation.AppToken)
                            .ConfigureAwait(false);
                        if (analysisAction == null)
                            continue;
                        target = analysisAction;
                    }

                    if (target == ScreenIds.Backup)
                    {
                        var backupAction = await TuiGuiBackup.RunAsync(context, cancellation.AppToken)
                            .ConfigureAwait(false);
                        if (backupAction == null)
                            continue;
                        target = backupAction;
                    }

                    var result = await shell.RunAsync(
                        target, returnToDashboardOnRootBack: true, cancellationToken: cancellation.AppToken).ConfigureAwait(false);
                    if (result != TuiShell.ReturnToDashboardExitCode)
                        return result;
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or PlatformNotSupportedException)
            {
                // Never trap the user in a broken dashboard on an unusual terminal; fall back to classic.
                context.StatusMessage = ex.Message;
            }
        }

        string startScreen = options.StartScreen ?? ScreenIds.DiskSelection;
        return await shell.RunAsync(startScreen, cancellation.AppToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The infrastructure providers (for example the Linux SMART provider) write
    /// diagnostic lines with <c>Console.WriteLine</c>. In a full screen terminal UI
    /// those writes would corrupt the rendered frames, so the global output is
    /// redirected after the console captured the real stream.
    /// </summary>
    private static void SilenceLibraryConsoleOutput()
    {
        Console.SetOut(TextWriter.Null);
        Console.SetError(TextWriter.Null);
    }

    /// <summary>Reads the persisted TUI theme preference and applies it before the first frame.</summary>
    private static void ApplyPersistedTheme(IServiceProvider provider)
    {
        try
        {
            var settings = provider.GetRequiredService<DiskChecker.Core.Interfaces.ISettingsService>();
            string preference = settings.GetTuiThemeAsync().GetAwaiter().GetResult();
            var requested = preference is "dark" or "light" or "contrast" ? preference : null;
            TuiThemeManager.SetVariant(TuiThemeEngine.ResolveVariant(requested, Environment.GetEnvironmentVariable));
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException)
        {
            // Invalid persisted theme falls back to environment/default detection.
        }
    }

    /// <summary>Reads the persisted UI language so the terminal starts in the user's language.</summary>
    private static string? ResolvePersistedLanguage(IServiceProvider provider)
    {
        try
        {
            var settings = provider.GetRequiredService<DiskChecker.Core.Interfaces.ISettingsService>();
            string language = settings.GetLanguageAsync().GetAwaiter().GetResult();
            return string.IsNullOrWhiteSpace(language) ? null : language;
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException)
        {
            return null;
        }
    }
}
