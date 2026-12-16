using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using DiskChecker.UI.Avalonia.Services;
using Xunit;

namespace DiskChecker.Tests;

public sealed class ArabicLocaleTests
{
    private static readonly Regex Placeholder = new(@"\{[^{}]*\}", RegexOptions.Compiled);
    private static readonly Regex CzechLetters =
        new("[áčďéěíňóřšťúůýžÁČĎÉĚÍŇÓŘŠŤÚŮÝŽ]", RegexOptions.Compiled);

    private static readonly HashSet<string> NonTranslatedKeys = new(StringComparer.Ordinal)
    {
        "Language.cs", "Nav.Language.cs", "Tui.About.SpectreCredit"
    };

    private static string LocalesDirectory => Path.Combine(AppContext.BaseDirectory, "Locales");

    private static Dictionary<string, string> Read(string name) =>
        JsonSerializer.Deserialize<Dictionary<string, string>>(
            File.ReadAllText(Path.Combine(LocalesDirectory, name + ".json")))!;

    [Fact]
    public void ArabicCatalogueHasEveryKeyWithMatchingPlaceholdersAndNewlines()
    {
        var english = Read("en");
        var arabic = Read("ar");

        Assert.Equal(english.Keys.OrderBy(k => k, StringComparer.Ordinal),
            arabic.Keys.OrderBy(k => k, StringComparer.Ordinal));

        foreach (var pair in english)
        {
            var value = arabic[pair.Key];
            Assert.False(string.IsNullOrWhiteSpace(value), pair.Key);
            Assert.Equal(NormalizePlaceholders(Placeholder.Matches(pair.Value).Select(m => m.Value)),
                NormalizePlaceholders(Placeholder.Matches(value).Select(m => m.Value)));
            Assert.Equal(CountNewlines(pair.Value), CountNewlines(value));
            Assert.DoesNotContain("[[", value, StringComparison.Ordinal);
        }
    }

    private static IEnumerable<string> NormalizePlaceholders(IEnumerable<string> placeholders) =>
        placeholders.Select(placeholder =>
            placeholder.Contains("yyyy", StringComparison.Ordinal) || placeholder.Contains("MM", StringComparison.Ordinal)
                ? Regex.Replace(placeholder, @"\{(\d+):[^{}]*\}", "{$1}")
                : placeholder);

    [Fact]
    public void ArabicCatalogueContainsNoCzechLeakage()
    {
        var arabic = Read("ar");
        var leaks = arabic
            .Where(pair => !NonTranslatedKeys.Contains(pair.Key) && CzechLetters.IsMatch(pair.Value))
            .Select(pair => pair.Key)
            .OrderBy(key => key, StringComparer.Ordinal)
            .ToList();

        Assert.Empty(leaks);
    }

    [Fact]
    public void ArabicCatalogueIsMostlyArabicAndKeepsNativeLanguageNames()
    {
        var arabic = Read("ar");
        var arabicLetters = new Regex("[\u0600-\u06FF]");
        var withArabic = arabic.Count(pair => arabicLetters.IsMatch(pair.Value));
        Assert.True(withArabic > 3400, $"Expected most entries translated, got {withArabic}");

        Assert.Equal("Čeština", arabic["Language.cs"]);
        Assert.Equal("English", arabic["Language.en"]);
        Assert.Equal("Deutsch", arabic["Language.de"]);
        Assert.Equal("dd/MM/yyyy HH:mm", arabic["Time.Format.DateTime"]);
    }

    [Fact]
    public void MainWindowNavigationAndUnknownOsKeysExistInAllLocales()
    {
        string[] required =
        {
            "Main.UnknownOs", "Main.Navigating.CertificateBrowser", "Main.Navigating.Backup",
            "Main.Navigating.Restore", "Main.Navigating.DiskSelection", "Main.Navigating.DiskCards",
            "Main.Navigating.SurfaceTest", "Main.Navigating.SmartCheck", "Main.Navigating.SeekTest",
            "Main.Navigating.AbsoluteDestructiveTest", "Main.Navigating.SafeDestructiveTest",
            "Main.Navigating.Analysis", "Main.Navigating.DiskComparison", "Main.Navigating.Report",
            "Main.Navigating.History", "Main.Navigating.Settings", "Main.Navigating.ExportImport"
        };
        foreach (var language in new[] { "cs", "en", "ar" })
        {
            var locale = new LocaleService();
            locale.SetLocale(language);
            foreach (var key in required)
            {
                var value = locale.Get(key);
                Assert.False(string.IsNullOrWhiteSpace(value), language + ":" + key);
                Assert.DoesNotContain("[[", value, StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public void LocaleServiceExposesRealArabicLocaleAndRtlFlow()
    {
        var locale = new LocaleService();

        Assert.Contains("ar", locale.GetAvailableLocales());
        Assert.DoesNotContain("languages", locale.GetAvailableLocales());
        Assert.Equal("العربية (RTL)", locale.GetLanguageDisplayName("ar"));

        locale.SetLocale("ar");

        Assert.True(locale.IsRightToLeft);
        Assert.Equal("موافق", locale.Get("Common.OK"));
        Assert.NotEqual("[[Tui.Dashboard.Title]]", locale.Get("Tui.Dashboard.Title"));
        Assert.DoesNotContain("[[", locale.Get("Tui.Dashboard.Title"), StringComparison.Ordinal);

        locale.SetLocale("cs");
        Assert.False(locale.IsRightToLeft);
        Assert.Equal("OK", locale.Get("Common.OK"));
    }

    private static int CountNewlines(string value) =>
        value.Replace("\\n", "\n", StringComparison.Ordinal).Count(c => c == '\n');
}
