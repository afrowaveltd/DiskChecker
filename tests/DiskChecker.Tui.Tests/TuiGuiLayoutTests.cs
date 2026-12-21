using DiskChecker.TUI.App;
using Terminal.Gui.Input;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;
using Xunit;

namespace DiskChecker.Tui.Tests;

public sealed class TuiGuiLayoutTests
{
    [Fact]
    public void ActionButtonsNeverLoseClicksToASiblingDefaultButton()
    {
        var window = new Window { Width = 80, Height = 24 };
        var frame = new FrameView { Title = "Actions", X = 0, Y = 0, Width = 40, Height = 6 };
        var body = TuiGuiLayout.CreateBody(frame);
        var refresh = new Button { X = 1, Y = 0, Text = "Refresh" };
        var back = new Button { X = 1, Y = 1, Text = "Back", IsDefault = true };
        TuiGuiLayout.AddActionButtons(body, refresh, back);
        window.Add(frame);

        int refreshClicks = 0;
        int backClicks = 0;
        refresh.Accepted += (_, _) => refreshClicks++;
        back.Accepted += (_, _) => backClicks++;

        refresh.InvokeCommand(Command.Accept);
        back.InvokeCommand(Command.Accept);

        Assert.False(refresh.IsDefault);
        Assert.False(back.IsDefault);
        Assert.Equal(1, refreshClicks);
        Assert.Equal(1, backClicks);
    }

    [Fact]
    public void TabNavigationReachesActionButtonsInsideTheFrame()
    {
        var window = new Window { Width = 80, Height = 24 };
        var filter = new TextField { X = 1, Y = 0, Width = 20, Height = 1 };
        window.Add(filter);
        var frame = new FrameView { Title = "Actions", X = 0, Y = 5, Width = 40, Height = 4 };
        var body = TuiGuiLayout.CreateBody(frame);
        var refresh = new Button { X = 1, Y = 0, Text = "Refresh" };
        var back = new Button { X = 1, Y = 1, Text = "Back" };
        TuiGuiLayout.AddActionButtons(body, refresh, back);
        window.Add(frame);

        window.SetFocus();
        var visited = new List<View>();
        for (int i = 0; i < 6; i++)
        {
            window.AdvanceFocus(NavigationDirection.Forward, TabBehavior.TabStop);
            if (window.MostFocused is { } focused)
                visited.Add(focused);
        }

        Assert.Contains(refresh, visited);
        Assert.Contains(back, visited);
    }
}
