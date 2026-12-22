using Terminal.Gui.App;
using Terminal.Gui.Views;

namespace DiskChecker.TUI.App;

/// <summary>
/// Native Terminal.Gui message and confirmation dialogs. Native screens must not call the
/// Spectre console dialogs while a Terminal.Gui application owns the terminal, because the
/// prompt would fight the active driver and corrupt the screen.
/// </summary>
public static class TuiGuiDialogs
{
    /// <summary>
    /// Confirm dialog button labels. Cancel is always last so it is the MessageBox default;
    /// only an explicit selection of the first button confirms the action.
    /// </summary>
    public static IReadOnlyList<string> ConfirmButtons(TuiContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return new[]
        {
            TuiGuiText.ForTerminal(context.L("Common.Continue")) ?? "Continue",
            TuiGuiText.ForTerminal(context.L("Common.Cancel")) ?? "Cancel"
        };
    }

    /// <summary>Maps a MessageBox button result to confirmation; dismissal or Cancel is false.</summary>
    public static bool IsConfirmed(int? selectedButtonIndex) => selectedButtonIndex == 0;

    public static void Info(IApplication app, TuiContext context, string title, string message) =>
        Show(app, context, title, message, error: false);

    public static void Warning(IApplication app, TuiContext context, string title, string message) =>
        Show(app, context, title, message, error: false);

    public static void Error(IApplication app, TuiContext context, string title, string message) =>
        Show(app, context, title, message, error: true);

    /// <summary>Shows a native confirmation dialog; Cancel is the default button.</summary>
    public static bool Confirm(IApplication app, TuiContext context, string title, string message,
        bool danger = false)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(context);
        var buttons = ConfirmButtons(context).ToArray();
        int? choice = danger
            ? MessageBox.ErrorQuery(app, Clean(title), Clean(message), buttons)
            : MessageBox.Query(app, Clean(title), Clean(message), buttons);
        return IsConfirmed(choice);
    }

    /// <summary>
    /// Lets the user choose one option from native buttons. Returns the zero-based option
    /// index or null when cancelled; Cancel is the last (default) button.
    /// </summary>
    public static int? Choose(IApplication app, TuiContext context, string title, string message,
        IReadOnlyList<string> options)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(options);
        if (options.Count == 0)
            return null;

        var buttons = options
            .Select(option => TuiGuiText.ForTerminal(option) ?? option)
            .Append(TuiGuiText.ForTerminal(context.L("Common.Cancel")) ?? "Cancel")
            .ToArray();
        int? choice = MessageBox.Query(app, Clean(title), Clean(message), buttons);
        return choice is >= 0 && choice.Value < options.Count ? choice : null;
    }

    private static void Show(IApplication app, TuiContext context, string title, string message, bool error)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(context);
        string ok = TuiGuiText.ForTerminal(context.L("Common.OK")) ?? "OK";
        if (error)
            MessageBox.ErrorQuery(app, Clean(title), Clean(message), ok);
        else
            MessageBox.Query(app, Clean(title), Clean(message), ok);
    }

    private static string Clean(string? text) => TuiGuiText.ForTerminal(text) ?? string.Empty;
}
