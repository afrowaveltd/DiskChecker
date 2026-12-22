using System.Text;
using DiskChecker.TUI.Services;
using Terminal.Gui.App;
using Terminal.Gui.Drivers;
using Terminal.Gui.Input;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace DiskChecker.TUI.App;

/// <summary>Pure content builder for the native Terminal.Gui About screen.</summary>
public static class TuiAboutModel
{
    private static readonly string[] CapabilityKeys =
    {
        "Tui.About.Capability.Detection",
        "Tui.About.Capability.Smart",
        "Tui.About.Capability.Surface",
        "Tui.About.Capability.Seek",
        "Tui.About.Capability.Destructive",
        "Tui.About.Capability.Certificates",
        "Tui.About.Capability.History",
        "Tui.About.Capability.Backup",
    };

    public static IReadOnlyList<string> BuildLines(TuiContext context, int wrapWidth = 78, bool unicode = true)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (wrapWidth < 20) wrapWidth = 20;

        var info = context.SystemInfo;
        var lines = new List<string>
        {
            context.L("Tui.About.Version", info.AppVersion),
            context.L("Settings.AboutDesc"),
            context.L("Settings.AboutCopyright"),
            string.Empty,
            context.L("Tui.About.System"),
            "  " + context.L("Tui.About.Label.Os") + ": " + info.OsName,
            "  " + context.L("Tui.About.Label.Kernel") + ": " + info.KernelVersion,
            "  " + context.L("Tui.About.Label.Cpu") + ": " + info.CpuInfo,
            "  " + context.L("Tui.About.Label.Ram") + ": " + info.RamInfo,
            "  " + context.L("Tui.About.Label.Runtime") + ": " + info.RuntimeInfo,
            "  " + context.L("Tui.About.Label.Version") + ": " + info.AppVersion,
            string.Empty,
            context.L("Tui.About.Capabilities")
        };

        var bullet = unicode ? "• " : "- ";
        foreach (var key in CapabilityKeys)
            lines.Add("  " + bullet + context.L(key));

        lines.Add(string.Empty);
        lines.Add(context.L("Tui.About.Libraries"));
        AddWrapped(lines, context.L("Tui.About.SpectreCredit"), wrapWidth);
        AddWrapped(lines, context.L("Tui.About.TerminalGuiCredit"), wrapWidth);
        lines.Add(string.Empty);
        lines.Add((unicode ? "⚠ " : "! ") + context.L("Tui.About.DestructiveWarningTitle"));
        AddWrapped(lines, context.L("Tui.About.DestructiveWarning"), wrapWidth);

        return lines;
    }

    private static void AddWrapped(List<string> lines, string text, int width)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var current = new StringBuilder();
        foreach (var word in words)
        {
            if (current.Length > 0 && current.Length + 1 + word.Length > width)
            {
                lines.Add("  " + current);
                current.Clear();
            }
            if (current.Length > 0) current.Append(' ');
            current.Append(word);
        }
        if (current.Length > 0) lines.Add("  " + current);
    }
}

/// <summary>
/// First natively migrated Terminal.Gui screen: compact About view with real system/runtime
/// facts, licenses and the destructive-test warning. The classic Spectre About remains for
/// <c>--screen about</c>/<c>--classic</c>.
/// </summary>
public static class TuiGuiAbout
{
    public static Task RunAsync(TuiContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        cancellationToken.ThrowIfCancellationRequested();

        using IApplication app = Terminal.Gui.App.Application.Create();
        app.Init();

        var colors = TuiGuiTheme.FromTheme(TuiThemeManager.Current, TuiThemeManager.ColorMode);
        using var window = new Window
        {
            Title = TuiGuiText.ForTerminal(context.L("Nav.About"))!,
            X = 0, Y = 0, Width = Dim.Fill(), Height = Dim.Fill()
        };
        window.SetScheme(TuiGuiTheme.ToTerminalScheme(colors));

        var lines = TuiAboutModel.BuildLines(context, Math.Max(40, context.Io.Width - 4),
            TuiThemeManager.SupportsUnicode);
        var content = new Label
        {
            Text = string.Join(Environment.NewLine, lines),
            X = 1, Y = 1,
            Width = Dim.Fill(2),
            Height = Dim.Fill(4)
        };
        var closeButton = new Button
        {
            Text = context.L("Common.Back"),
            X = 1, Y = Pos.AnchorEnd(2)
        };
        closeButton.Accepted += (_, _) => app.RequestStop(window);
        window.Add(content);
        TuiGuiLayout.AddActionButtons(window, closeButton);
        window.KeyDown += (_, key) =>
        {
            if (key.KeyCode == KeyCode.Esc)
            {
                key.Handled = true;
                app.RequestStop(window);
            }
        };

        app.Run(window);
        return Task.CompletedTask;
    }
}
