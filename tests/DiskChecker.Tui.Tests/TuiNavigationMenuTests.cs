using DiskChecker.TUI.Screens;
using DiskChecker.TUI.Services;
using DiskChecker.Tui.Tests.Support;
using Xunit;

namespace DiskChecker.Tui.Tests;

public sealed class TuiNavigationMenuTests
{
    [Fact]
    public async Task ClassicBackupOffersMainMenuWithoutDisk()
    {
        using var harness = TestHarness.Create();
        harness.Context.Selection.SelectedDisk = null;
        harness.Io.EnqueueChoice(TuiKeys.MainMenu);

        var result = await new BackupScreen().ShowAsync(harness.Context, TestContext.Current.CancellationToken);

        Assert.Equal(ScreenAction.Menu, result.Action);
        Assert.True(harness.Io.Contains("Navigace"));
    }

    [Fact]
    public async Task ClassicRestoreOffersMainMenu()
    {
        using var harness = TestHarness.Create();
        string emptyRoot = BackupTestFixtures.NewDirectory(harness.Root, "empty");
        var screen = new RestoreScreen { ScanRoots = new[] { emptyRoot } };
        harness.Io.EnqueueChoice(TuiKeys.MainMenu);

        var result = await screen.ShowAsync(harness.Context, TestContext.Current.CancellationToken);

        Assert.Equal(ScreenAction.Menu, result.Action);
    }

    [Fact]
    public async Task ClassicSettingsOffersMainMenu()
    {
        using var harness = TestHarness.Create();
        harness.Io.EnqueueChoice(TuiKeys.MainMenu);

        var result = await new SettingsScreen().ShowAsync(harness.Context, TestContext.Current.CancellationToken);

        Assert.Equal(ScreenAction.Menu, result.Action);
    }
}
