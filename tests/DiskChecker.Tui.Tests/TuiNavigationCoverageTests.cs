using System.Linq;
using DiskChecker.TUI.App;
using DiskChecker.Tui.Tests.Support;
using Xunit;

namespace DiskChecker.Tui.Tests;

public sealed class TuiNavigationCoverageTests
{
    [Fact]
    public void DashboardOffersEveryPrimaryScreenWithLocalizedLabels()
    {
        using var harness = TestHarness.Create(language: "cs");
        var state = TuiDashboardModel.Create(harness.Context, System.Array.Empty<DiskChecker.Core.Models.CoreDriveInfo>(), "ok");

        string[] expected =
        {
            DiskChecker.TUI.Screens.ScreenIds.DiskSelection,
            DiskChecker.TUI.Screens.ScreenIds.DiskCards,
            DiskChecker.TUI.Screens.ScreenIds.SmartCheck,
            DiskChecker.TUI.Screens.ScreenIds.SurfaceTest,
            DiskChecker.TUI.Screens.ScreenIds.SeekTest,
            DiskChecker.TUI.Screens.ScreenIds.SafeDestructive,
            DiskChecker.TUI.Screens.ScreenIds.AbsoluteDestructive,
            DiskChecker.TUI.Screens.ScreenIds.Analysis,
            DiskChecker.TUI.Screens.ScreenIds.Comparison,
            DiskChecker.TUI.Screens.ScreenIds.History,
            DiskChecker.TUI.Screens.ScreenIds.Certificates,
            DiskChecker.TUI.Screens.ScreenIds.Report,
            DiskChecker.TUI.Screens.ScreenIds.Backup,
            DiskChecker.TUI.Screens.ScreenIds.Restore,
            DiskChecker.TUI.Screens.ScreenIds.Settings,
            DiskChecker.TUI.Screens.ScreenIds.About
        };

        foreach (var id in expected)
        {
            Assert.Contains(state.Navigation, item => item.Id == id);
        }

        Assert.All(state.Navigation, item =>
        {
            Assert.False(string.IsNullOrWhiteSpace(item.Label));
            Assert.DoesNotContain("[[", item.Label);
        });
    }
}
