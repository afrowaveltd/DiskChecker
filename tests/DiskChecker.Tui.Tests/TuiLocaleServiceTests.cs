using DiskChecker.TUI.Services;
using DiskChecker.Tui.Tests.Support;
using Xunit;

namespace DiskChecker.Tui.Tests;

public sealed class TuiLocaleServiceTests
{
    [Fact]
    public void LoadsCzechAndEnglishCatalogs()
    {
        var locale = new TuiLocaleService(TestPaths.LocalesDirectory);
        Assert.Contains("cs", locale.AvailableLocales);
        Assert.Contains("en", locale.AvailableLocales);
        Assert.True(locale.KeyCount > 100);
    }

    [Fact]
    public void SwitchingLocaleChangesVocabulary()
    {
        var locale = new TuiLocaleService(TestPaths.LocalesDirectory);
        string czech = locale.GetString("Nav.DiskSelection");
        locale.SetLocale("en");
        string english = locale.GetString("Nav.DiskSelection");

        Assert.False(string.IsNullOrWhiteSpace(czech));
        Assert.False(string.IsNullOrWhiteSpace(english));
        Assert.NotEqual(czech, english);
        Assert.Equal("en", locale.CurrentLocale);
    }

    [Fact]
    public void MissingKeysUseVisibleMarker()
    {
        var locale = new TuiLocaleService(TestPaths.LocalesDirectory);
        Assert.Equal("[[This.Key.Does.Not.Exist]]", locale.GetString("This.Key.Does.Not.Exist"));
    }

    [Fact]
    public void FormattingArgumentsAreApplied()
    {
        var locale = new TuiLocaleService(TestPaths.LocalesDirectory);
        Assert.Equal("fallback", locale.GetString("Test.Key.WithArgument", "fallback"));
        locale.SetLocale("cs");
        string formatted = locale.Get("Analysis.Status.AnalysisProgress", "42");
        Assert.Contains("42", formatted, StringComparison.Ordinal);
    }

    [Fact]
    public void UnknownLocaleFallsBackToCzech()
    {
        var locale = new TuiLocaleService(TestPaths.LocalesDirectory);
        locale.SetLocale("xx");
        Assert.Equal("cs", locale.CurrentLocale);
        Assert.False(string.IsNullOrWhiteSpace(locale.GetString("Nav.DiskSelection")));
    }

    [Fact]
    public void LocaleChangedEventFires()
    {
        var locale = new TuiLocaleService(TestPaths.LocalesDirectory);
        int raised = 0;
        locale.LocaleChanged += (_, _) => raised++;
        locale.SetLocale("en");
        Assert.Equal(1, raised);
    }

    [Fact]
    public void ExplicitLocaleLookupDoesNotChangeActiveLocale()
    {
        var locale = new TuiLocaleService(TestPaths.LocalesDirectory);
        locale.SetLocale("cs");
        string english = locale.GetString("en", "Notification.Email.Title", "fallback");
        string czech = locale.GetString("cs", "Notification.Email.Title", "fallback");

        Assert.Contains("Disk Test Report", english);
        Assert.Contains("Zpráva o Testu Disku", czech);
        Assert.Equal("cs", locale.CurrentLocale);
    }

    [Fact]
    public void DiscoversNewDictionariesAutomaticallyWithNativeNamesAndRtlMetadata()
    {
        string directory = Directory.CreateTempSubdirectory("dc-tui-locales-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(directory, "cs.json"), "{\"Common.OK\":\"OK\"}");
            File.WriteAllText(Path.Combine(directory, "en.json"), "{\"Common.OK\":\"OK-EN\"}");
            File.WriteAllText(Path.Combine(directory, "ar.json"), "{\"Common.OK\":\"موافق\"}");
            File.WriteAllText(Path.Combine(directory, "languages.json"), """
            [
              {"code":"cs","name":"Czech","native":"Česky"},
              {"code":"en","name":"English","native":"English"},
              {"code":"ar","name":"Arabic","native":"العربية","rtl":1}
            ]
            """);

            var locale = new TuiLocaleService(directory);

            Assert.Equal(new[] { "cs", "en", "ar" }, locale.AvailableLocales);
            Assert.DoesNotContain("languages", locale.AvailableLocales);
            var arabic = Assert.Single(locale.AvailableLanguages, item => item.Code == "ar");
            Assert.Equal("العربية", arabic.NativeName);
            Assert.True(arabic.IsRightToLeft);
            Assert.Equal("العربية (RTL)", locale.GetLanguageDisplayName("ar"));

            locale.SetLocale("ar");
            Assert.True(locale.IsRightToLeft);
            Assert.Equal("موافق", locale.GetString("Common.OK"));

            locale.SetLocale("cs");
            Assert.False(locale.IsRightToLeft);
            Assert.Equal("OK", locale.GetString("Common.OK"));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void TerminalKeysUsedByTheShellExist()
    {
        var locale = new TuiLocaleService(TestPaths.LocalesDirectory);
        string[] keys =
        {
            "Nav.DiskSelection", "Nav.DiskCards", "Nav.SurfaceTest", "Nav.SmartCheck", "Nav.SeekTest",
            "Nav.DestructiveTest", "Nav.SafeDestructiveTest", "Nav.Analysis", "Nav.Comparison", "Nav.Report",
            "Nav.History", "Nav.Certificates", "Nav.Backup", "Nav.Restore", "Nav.Settings",
        };

        foreach (string key in keys)
        {
            string value = locale.GetString(key);
            Assert.DoesNotContain("[[", value, StringComparison.Ordinal);
        }
    }
}
