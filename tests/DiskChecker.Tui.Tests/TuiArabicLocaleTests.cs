using DiskChecker.TUI.Services;
using DiskChecker.Tui.Tests.Support;
using Xunit;

namespace DiskChecker.Tui.Tests;

public sealed class TuiArabicLocaleTests
{
    [Fact]
    public void RealArabicDictionaryIsDiscoveredAndSwitchesWithRtlMetadata()
    {
        var locale = new TuiLocaleService(TestPaths.LocalesDirectory);

        Assert.Contains("ar", locale.AvailableLocales);
        Assert.DoesNotContain("languages", locale.AvailableLocales);
        var arabic = Assert.Single(locale.AvailableLanguages, item => item.Code == "ar");
        Assert.Equal("العربية", arabic.NativeName);
        Assert.True(arabic.IsRightToLeft);
        Assert.Equal("العربية (RTL)", locale.GetLanguageDisplayName("ar"));

        locale.SetLocale("ar");

        Assert.True(locale.IsRightToLeft);
        Assert.True(locale.KeyCount > 3000);
        Assert.NotEqual("[[Tui.Dashboard.Title]]", locale.GetString("Tui.Dashboard.Title"));
        Assert.DoesNotContain("[[", locale.GetString("Tui.Dashboard.Title"), StringComparison.Ordinal);

        locale.SetLocale("cs");
        Assert.False(locale.IsRightToLeft);
    }
}
