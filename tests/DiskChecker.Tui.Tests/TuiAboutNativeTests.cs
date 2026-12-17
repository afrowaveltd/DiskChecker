using System.Linq;
using DiskChecker.TUI.App;
using DiskChecker.Tui.Tests.Support;
using Xunit;

namespace DiskChecker.Tui.Tests;

public sealed class TuiAboutNativeTests
{
    [Fact]
    public void NativeAboutShowsRealEnvironmentLicensesAndWarning()
    {
        using var harness = TestHarness.Create(language: "en");

        var lines = TuiAboutModel.BuildLines(harness.Context, wrapWidth: 78, unicode: true);
        var text = string.Join("\n", lines);

        Assert.Contains(harness.Context.SystemInfo.AppVersion, text);
        Assert.Contains(harness.Context.SystemInfo.OsName, text);
        Assert.Contains(harness.Context.SystemInfo.RuntimeInfo, text);
        Assert.Contains("Terminal.Gui 2.2.2", text);
        Assert.Contains("Spectre.Console 0.57", text);
        Assert.Contains("destructive tests", text, System.StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("[[", text);
        Assert.All(lines, line => Assert.DoesNotContain("\n", line));
    }

    [Fact]
    public void AsciiAboutUsesPlainBulletsAndNeverLeaksFormatKeys()
    {
        using var harness = TestHarness.Create(language: "cs");

        var lines = TuiAboutModel.BuildLines(harness.Context, wrapWidth: 60, unicode: false);
        var text = string.Join("\n", lines);

        Assert.DoesNotContain("•", text);
        Assert.DoesNotContain("⚠", text);
        Assert.Contains("- ", text);
        Assert.DoesNotContain("[[", text);
        Assert.True(lines.Count > 8);
        Assert.All(lines, line => Assert.True(line.Length <= 80, line));
    }
}
