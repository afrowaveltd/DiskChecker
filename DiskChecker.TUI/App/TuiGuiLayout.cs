using System.Runtime.CompilerServices;
using Terminal.Gui.App;
using Terminal.Gui.Drawing;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace DiskChecker.TUI.App;

/// <summary>
/// Normalizes localized text for Terminal.Gui. Terminal.Gui 2.2.2 measures emoji
/// variation selectors (U+FE0F) as zero width while terminals render such sequences two
/// cells wide; the one-cell drift lets labels and list rows overdraw the adjacent frame
/// border. Stripping variation selectors makes measured and rendered widths agree.
/// </summary>
public static class TuiGuiText
{
    public static string? ForTerminal(string? text) =>
        string.IsNullOrEmpty(text) || !text.Contains('\uFE0F')
            ? text
            : text.Replace("\uFE0F", string.Empty, StringComparison.Ordinal);
}

/// <summary>Shared layout helpers for the native Terminal.Gui screens.</summary>
public static class TuiGuiLayout
{
    /// <summary>
    /// Terminal.Gui 2.x defaults FrameView to a rounded tab-style title and gives
    /// buttons an opaque shadow that overlaps adjacent rows. DiskChecker uses
    /// compact single-line frames and flat buttons everywhere so layouts and mouse
    /// hit boxes stay predictable.
    /// </summary>
    [ModuleInitializer]
    internal static void InitializeTerminalGuiDefaults()
    {
        FrameView.DefaultBorderStyle = LineStyle.Single;
        Button.DefaultShadow = ShadowStyles.None;
    }

    /// <summary>Configures a frame for compact single-line title rendering and keyboard focus.</summary>
    public static void ConfigureFrame(FrameView frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        frame.BorderStyle = LineStyle.Single;
        frame.Border.Thickness = new Thickness(1);
        frame.Border.Settings = BorderSettings.Title;
        // A non-focusable parent makes Terminal.Gui refuse SetFocus for every
        // descendant, silently disabling Tab/Enter/Space and mouse activation.
        frame.CanFocus = true;
        // Terminal.Gui builds the Tab chain from direct children only, so a frame
        // marked NoStop hides its buttons and lists from keyboard navigation.
        frame.TabStop = TabBehavior.TabStop;
    }

    /// <summary>
    /// Creates the inner content body for an action FrameView. Keeping one focusable
    /// container with direct children keeps mouse hit-testing and Tab focus working.
    /// </summary>
    public static View CreateBody(FrameView frame)
    {
        ConfigureFrame(frame);
        return frame;
    }

    /// <summary>
    /// Adds action buttons to a frame body. Terminal.Gui 2.2.2 redirects
    /// <see cref="Command.Accept"/> from a non-default button to a sibling marked
    /// <see cref="Button.IsDefault"/> and swallows the clicked button's
    /// <see cref="View.Accepted"/> event, so sibling action buttons must never be
    /// default accept targets. Enter/Space on the focused button still activates it.
    /// </summary>
    public static void AddActionButtons(View body, params Button[] buttons)
    {
        ArgumentNullException.ThrowIfNull(body);
        ArgumentNullException.ThrowIfNull(buttons);
        foreach (var button in buttons)
        {
            ArgumentNullException.ThrowIfNull(button);
            button.IsDefault = false;
            button.Text = TuiGuiText.ForTerminal(button.Text) ?? string.Empty;
            body.Add(button);
        }
    }

    /// <summary>Applies the active theme to a window and forces a full redraw.</summary>
    public static void ApplyTheme(Window window, IApplication app)
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(app);
        var colors = TuiGuiTheme.FromTheme(TuiThemeManager.Current, TuiThemeManager.ColorMode);
        window.SetScheme(TuiGuiTheme.ToTerminalScheme(colors));
        app.LayoutAndDraw(true);
    }
}
