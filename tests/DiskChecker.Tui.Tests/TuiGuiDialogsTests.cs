using DiskChecker.TUI.App;
using DiskChecker.Tui.Tests.Support;
using Xunit;

namespace DiskChecker.Tui.Tests;

public sealed class TuiGuiDialogsTests
{
    [Fact]
    public void ConfirmButtonsPutCancelLastAndOnlyExplicitFirstChoiceConfirms()
    {
        using var harness = TestHarness.Create(language: "en");

        var buttons = TuiGuiDialogs.ConfirmButtons(harness.Context);

        Assert.Equal(2, buttons.Count);
        Assert.Equal("Continue", buttons[0]);
        Assert.Equal("Cancel", buttons[1]);
        Assert.True(TuiGuiDialogs.IsConfirmed(0));
        Assert.False(TuiGuiDialogs.IsConfirmed(1));
        Assert.False(TuiGuiDialogs.IsConfirmed(null));
        Assert.False(TuiGuiDialogs.IsConfirmed(-1));
    }

    [Fact]
    public void ConfirmButtonsAreLocalizedNonEmptyAndCarryNoVariationSelectors()
    {
        using var cs = TestHarness.Create(language: "cs");
        using var en = TestHarness.Create(language: "en");
        using var ar = TestHarness.Create(language: "ar");

        foreach (var harness in new[] { cs, en, ar })
        {
            var buttons = TuiGuiDialogs.ConfirmButtons(harness.Context);
            Assert.Equal(2, buttons.Count);
            Assert.All(buttons, label =>
            {
                Assert.False(string.IsNullOrWhiteSpace(label));
                Assert.DoesNotContain("\uFE0F", label, StringComparison.Ordinal);
            });
            Assert.NotEqual(buttons[0], buttons[1]);
        }
    }

    [Fact]
    public void NativeScreensDoNotUseSpectreConsoleDialogs()
    {
        string directory = Path.Combine(TestPaths.RepositoryRoot, "DiskChecker.TUI", "App");
        var offenders = Directory.GetFiles(directory, "*.cs")
            .Where(file => File.ReadAllText(file).Contains("context.Dialogs", StringComparison.Ordinal))
            .Select(Path.GetFileName)
            .ToArray();

        Assert.Empty(offenders);
    }
}
