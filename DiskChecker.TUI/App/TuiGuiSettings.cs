using DiskChecker.Core.Interfaces;
using DiskChecker.TUI.Screens;
using DiskChecker.TUI.Services;
using Terminal.Gui.App;
using Terminal.Gui.Drivers;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace DiskChecker.TUI.App;

/// <summary>Pure option cycling/formatting for the native quick-settings screen.</summary>
public static class TuiSettingsOverviewModel
{
    /// <summary>
    /// Cycles through the languages discovered from Locales/*.json (plus languages.json
    /// metadata). Adding a dictionary automatically adds it to this cycle/menu.
    /// </summary>
    public static string NextLanguage(string? current, IReadOnlyList<string>? available = null)
    {
        var languages = (available ?? Array.Empty<string>())
            .Where(code => !string.IsNullOrWhiteSpace(code))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (languages.Length == 0)
            return string.Equals(current, "en", StringComparison.OrdinalIgnoreCase) ? "cs" : "en";

        int index = Array.FindIndex(languages, code =>
            string.Equals(code, current, StringComparison.OrdinalIgnoreCase));
        return languages[(index + 1) % languages.Length];
    }

    /// <summary>Native language name with an RTL marker when languages.json marks it RTL.</summary>
    public static string DescribeLanguage(string? code, TuiContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var effective = string.IsNullOrWhiteSpace(code) ? context.Locale.CurrentLocale : code;
        var info = context.Locale.GetLanguageInfo(effective);
        if (string.IsNullOrWhiteSpace(info.NativeName))
            return effective ?? string.Empty;
        return info.IsRightToLeft ? $"{info.NativeName} (RTL)" : info.NativeName;
    }

    public static string NextTheme(string? current) => current?.Trim().ToLowerInvariant() switch
    {
        "auto" or null or "" => "dark",
        "dark" => "light",
        "light" => "contrast",
        _ => "auto"
    };

    public static string NextReportLanguage(string? current) => current?.Trim().ToLowerInvariant() switch
    {
        "follow" or null or "" => "cs",
        "cs" => "en",
        _ => "follow"
    };

    public static string DescribeTheme(string? theme, TuiContext context) =>
        context.L(theme?.Trim().ToLowerInvariant() switch
        {
            "dark" => "Tui.Settings.Theme.Dark",
            "light" => "Tui.Settings.Theme.Light",
            "contrast" => "Tui.Settings.Theme.HighContrast",
            _ => "Tui.Settings.Theme.Auto"
        });

    public static string DescribeReportLanguage(string? reportLanguage, TuiContext context) =>
        reportLanguage?.Trim().ToLowerInvariant() switch
        {
            "cs" => "cs",
            "en" => "en",
            _ => context.L("Settings.ReportLanguageFollow")
        };

    public static string DescribeLogging(bool enabled, TuiContext context) =>
        context.L(enabled ? "Tui.Settings.Overview.On" : "Tui.Settings.Overview.Off");
}

/// <summary>
/// Native quick-settings screen: language, terminal theme, certificate language and
/// logging are editable and saved immediately; advanced settings (database/backup/email)
/// hand off to the classic Settings screen without losing any existing functionality.
/// </summary>
public static class TuiGuiSettings
{
    public static async Task<string?> RunAsync(TuiContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        cancellationToken.ThrowIfCancellationRequested();

        var settings = context.GetService<ISettingsService>();
        using IApplication app = Terminal.Gui.App.Application.Create();
        app.Init();

        var colors = TuiGuiTheme.FromTheme(TuiThemeManager.Current, TuiThemeManager.ColorMode);
        using var window = new Window
        {
            Title = TuiGuiText.ForTerminal(context.L("Nav.Settings"))!,
            X = 0, Y = 0, Width = Dim.Fill(), Height = Dim.Fill()
        };
        window.SetScheme(TuiGuiTheme.ToTerminalScheme(colors));

        var hint = new Label
        {
            X = 1, Y = 1, Width = Dim.Fill(2), Height = 3,
            Text = context.L("Tui.Settings.Overview.Hint")
        };
        var status = new Label
        {
            X = 1, Y = 4, Width = Dim.Fill(2), Height = 1,
            Text = settings == null ? context.L("Tui.Settings.Overview.NoSettings") : string.Empty
        };
        window.Add(hint, status);

        var actions = new FrameView
        {
            X = 0, Y = Pos.AnchorEnd(11), Width = Dim.Fill(), Height = 11
        };
        var actionsBody = TuiGuiLayout.CreateBody(actions);
        var languageButton = new Button { X = 1, Y = 0 };
        var themeButton = new Button { X = 1, Y = 1 };
        var reportLanguageButton = new Button { X = 1, Y = 2 };
        var loggingButton = new Button { X = 1, Y = 3 };
        var classicButton = new Button
        {
            X = 1, Y = 5,
            Text = context.L("Tui.Settings.Overview.Classic")
        };
        var closeButton = new Button
        {
            X = Pos.Right(classicButton) + 1, Y = 5,
            Text = context.L("Tui.Settings.Overview.Back")
        };
        TuiGuiLayout.AddActionButtons(actionsBody, languageButton, themeButton, reportLanguageButton, loggingButton, classicButton, closeButton);
        window.Add(actions);

        string? nextScreen = null;
        void Close()
        {
            nextScreen = null;
            app.RequestStop(window);
        }
        classicButton.Accepted += (_, _) =>
        {
            nextScreen = ScreenIds.Settings;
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

        string language = "cs";
        string theme = "auto";
        string reportLanguage = "follow";
        bool logging = true;

        void RefreshButtons()
        {
            hint.Text = context.L("Tui.Settings.Overview.Hint");
            languageButton.Text = context.L("Settings.Language") + ": " +
                                  TuiSettingsOverviewModel.DescribeLanguage(language, context);
            themeButton.Text = context.L("Tui.Settings.Theme") + ": " +
                               TuiSettingsOverviewModel.DescribeTheme(theme, context);
            reportLanguageButton.Text = context.L("Settings.ReportLanguageLabel") + ": " +
                                        TuiSettingsOverviewModel.DescribeReportLanguage(reportLanguage, context);
            loggingButton.Text = context.L("Tui.Settings.Overview.Logging") + ": " +
                                 TuiSettingsOverviewModel.DescribeLogging(logging, context);
            app.LayoutAndDraw();
        }

        if (settings != null)
        {
            try
            {
                language = await settings.GetLanguageAsync().ConfigureAwait(false);
                theme = await settings.GetTuiThemeAsync().ConfigureAwait(false);
                reportLanguage = await settings.GetReportLanguageAsync().ConfigureAwait(false);
                logging = await settings.GetEnableLoggingAsync().ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException)
            {
                status.Text = context.L("Tui.Settings.Overview.SaveFailed", ex.Message);
            }

            async Task SaveAndStatus(Func<Task> save, string okMessage)
            {
                try
                {
                    await save().ConfigureAwait(false);
                    status.Text = okMessage;
                }
                catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException)
                {
                    status.Text = context.L("Tui.Settings.Overview.SaveFailed", ex.Message);
                }
                RefreshButtons();
            }

            languageButton.Accepted += async (_, _) =>
            {
                language = TuiSettingsOverviewModel.NextLanguage(language, context.Locale.AvailableLocales);
                await SaveAndStatus(() => settings.SetLanguageAsync(language),
                    context.L("Settings.LanguageChanged", language)).ConfigureAwait(false);
                context.Locale.SetLocale(language);
                RefreshButtons();
            };
            themeButton.Accepted += async (_, _) =>
            {
                theme = TuiSettingsOverviewModel.NextTheme(theme);
                var selected = theme;
                await SaveAndStatus(() => settings.SetTuiThemeAsync(selected),
                    context.L("Tui.Settings.SavedBody")).ConfigureAwait(false);
                ApplyTheme(selected);
                TuiGuiLayout.ApplyTheme(window, app);
                RefreshButtons();
            };
            reportLanguageButton.Accepted += async (_, _) =>
            {
                reportLanguage = TuiSettingsOverviewModel.NextReportLanguage(reportLanguage);
                var selected = reportLanguage;
                await SaveAndStatus(() => settings.SetReportLanguageAsync(selected),
                    context.L("Tui.Settings.SavedBody")).ConfigureAwait(false);
            };
            loggingButton.Accepted += async (_, _) =>
            {
                logging = !logging;
                var selected = logging;
                await SaveAndStatus(() => settings.SetEnableLoggingAsync(selected),
                    context.L("Tui.Settings.SavedBody")).ConfigureAwait(false);
            };
        }

        RefreshButtons();
#pragma warning disable CA2016
        app.Run(window);
#pragma warning restore CA2016
        await Task.CompletedTask;
        return nextScreen;
    }

    private static void ApplyTheme(string preference)
    {
        var requested = preference is "dark" or "light" or "contrast" ? preference : null;
        TuiThemeManager.SetVariant(TuiThemeEngine.ResolveVariant(requested, Environment.GetEnvironmentVariable));
    }
}
