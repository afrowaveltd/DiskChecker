using DiskChecker.UI.Avalonia.Services;
using Xunit;

namespace DiskChecker.Tests;

public sealed class AvaloniaKeyLocalizationTests
{
    [Theory]
    [InlineData("cs", "Export / import dat", "Latence přístupů (Seek)")]
    [InlineData("en", "Export / import data", "Seek latency")]
    public void SettingsAndSeekTabHaveExplicitLabels(
        string language, string exportImport, string seekLatency)
    {
        var locale = new LocaleService();
        locale.SetLocale(language);
        Assert.Equal(exportImport, locale.Get("Settings.ExportImport"));
        Assert.Equal(seekLatency, locale.Get("DiskCardDetailView.SeekLatency"));
    }
    [Fact]
    public void DestructiveLabelsSwitchWithoutCzechFallback()
    {
        var locale = new LocaleService();
        locale.SetLocale("cs");
        Assert.Equal("Vzorek", locale.Get("DestructiveTest.Chart.Sample"));
        Assert.Equal("Zapsáno", locale.Get("DestructiveTest.Sanitize.Written"));
        locale.SetLocale("en");
        Assert.Equal("Sample", locale.Get("DestructiveTest.Chart.Sample"));
        Assert.Equal("Written", locale.Get("DestructiveTest.Sanitize.Written"));
        Assert.Equal("3/10 seeks", locale.Get("DestructiveTest.Detail.Seeks", 3, 10));
        locale.SetLocale("cs");
        Assert.Equal("3/10 seeků", locale.Get("DestructiveTest.Detail.Seeks", 3, 10));
    }
}
