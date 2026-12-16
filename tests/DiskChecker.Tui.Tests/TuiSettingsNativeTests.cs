using DiskChecker.TUI.App;
using DiskChecker.Tui.Tests.Support;
using Xunit;

namespace DiskChecker.Tui.Tests;

public sealed class TuiSettingsNativeTests
{
    [Fact]
    public void OptionCyclesCoverAllSupportedValues()
    {
        Assert.Equal("en", TuiSettingsOverviewModel.NextLanguage("cs"));
        Assert.Equal("cs", TuiSettingsOverviewModel.NextLanguage("en"));
        Assert.Equal("en", TuiSettingsOverviewModel.NextLanguage(null));

        Assert.Equal("dark", TuiSettingsOverviewModel.NextTheme("auto"));
        Assert.Equal("light", TuiSettingsOverviewModel.NextTheme("dark"));
        Assert.Equal("contrast", TuiSettingsOverviewModel.NextTheme("light"));
        Assert.Equal("auto", TuiSettingsOverviewModel.NextTheme("contrast"));

        Assert.Equal("cs", TuiSettingsOverviewModel.NextReportLanguage("follow"));
        Assert.Equal("en", TuiSettingsOverviewModel.NextReportLanguage("cs"));
        Assert.Equal("follow", TuiSettingsOverviewModel.NextReportLanguage("en"));
    }

    [Fact]
    public void LanguageCycleUsesDiscoveredLocalesAndFallsBackToCzechEnglish()
    {
        var available = new[] { "cs", "en", "ar" };
        Assert.Equal("en", TuiSettingsOverviewModel.NextLanguage("cs", available));
        Assert.Equal("ar", TuiSettingsOverviewModel.NextLanguage("en", available));
        Assert.Equal("cs", TuiSettingsOverviewModel.NextLanguage("ar", available));
        Assert.Equal("cs", TuiSettingsOverviewModel.NextLanguage("unknown", available));
        Assert.Equal("en", TuiSettingsOverviewModel.NextLanguage("ar", System.Array.Empty<string>()));
        Assert.Equal("cs", TuiSettingsOverviewModel.NextLanguage("en", System.Array.Empty<string>()));
    }

    [Fact]
    public void LanguageDescriptionUsesNativeNameAndRtlMarker()
    {
        using var harness = TestHarness.Create(language: "en");

        Assert.Equal("العربية (RTL)", TuiSettingsOverviewModel.DescribeLanguage("ar", harness.Context));
        Assert.Equal("Česky", TuiSettingsOverviewModel.DescribeLanguage("cs", harness.Context));
        Assert.Equal("English", TuiSettingsOverviewModel.DescribeLanguage("en", harness.Context));
    }

    [Fact]
    public void DescriptionsAreLocalizedAndNeverLeakKeys()
    {
        using var cs = TestHarness.Create(language: "cs");
        using var en = TestHarness.Create(language: "en");

        Assert.Equal("Automaticky (prostředí)", TuiSettingsOverviewModel.DescribeTheme("auto", cs.Context));
        Assert.Equal("Tmavý", TuiSettingsOverviewModel.DescribeTheme("dark", cs.Context));
        Assert.Equal("Vysoký kontrast", TuiSettingsOverviewModel.DescribeTheme("contrast", cs.Context));
        Assert.Equal("zapnuto", TuiSettingsOverviewModel.DescribeLogging(true, cs.Context));
        Assert.Equal("vypnuto", TuiSettingsOverviewModel.DescribeLogging(false, cs.Context));
        Assert.Equal("Podle jazyka aplikace", TuiSettingsOverviewModel.DescribeReportLanguage("follow", cs.Context));

        var enText = string.Join("|",
            TuiSettingsOverviewModel.DescribeTheme("auto", en.Context),
            TuiSettingsOverviewModel.DescribeReportLanguage("follow", en.Context),
            TuiSettingsOverviewModel.DescribeLogging(true, en.Context));
        Assert.Contains("Automatic", enText);
        Assert.Contains("application language", enText, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("on", enText);
        Assert.DoesNotContain("[[", enText);
        Assert.DoesNotContain("[[", TuiSettingsOverviewModel.DescribeTheme("contrast", cs.Context));
    }
}
