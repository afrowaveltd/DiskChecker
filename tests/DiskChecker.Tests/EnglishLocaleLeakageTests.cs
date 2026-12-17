using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using DiskChecker.UI.Avalonia.Services;
using Xunit;

namespace DiskChecker.Tests;

public sealed class EnglishLocaleLeakageTests
{
    private static readonly Regex CzechLetters =
        new("[áčďéěíňóřšťúůýžÁČĎÉĚÍŇÓŘŠŤÚŮÝŽ]", RegexOptions.Compiled);

    [Fact]
    public void EnglishCatalogueContainsNoHardcodedCzechUserText()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Locales", "en.json");
        var catalogue = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path));
        Assert.NotNull(catalogue);

        // Proper names and the language's own native name are intentionally not translated.
        var allowed = new HashSet<string>(StringComparer.Ordinal)
        {
            "Language.cs",
            "Nav.Language.cs",
            "Tui.About.SpectreCredit"
        };

        var leaks = catalogue!
            .Where(pair => !allowed.Contains(pair.Key) && CzechLetters.IsMatch(pair.Value))
            .Select(pair => pair.Key)
            .OrderBy(key => key, StringComparer.Ordinal)
            .ToList();

        Assert.Empty(leaks);
    }

    [Fact]
    public void AnalysisAndSafeDestructiveViewModelKeysExistInBothLocales()
    {
        string[] required =
        {
            "Analysis.Smart.NoTrends",
            "Analysis.Smart.SnapshotCount",
            "Analysis.Smart.SnapshotStatus",
            "Analysis.Smart.Prediction",
            "Analysis.Status.ZoomDetailFailed",
            "Analysis.Status.LoadFailed",
            "Analysis.Status.DetailLoaded",
            "Analysis.Status.DetailFailed",
            "Analysis.Anomaly.Detail",
            "Analysis.Stall.Detail",
            "SafeDestructive.Log.Mode",
            "SafeDestructive.Status.BackupVerifiedSourceUntouched",
            "SafeDestructive.Error.BackupContainsPadding",
            "SafeDestructive.Results.Header",
            "SafeDestructive.Certificate.TestType.BackupRestore",
            "SafeDestructive.Notes.BackupRestore",
            "SafeDestructive.BackupVerify.ChecksumMismatch",
            "SafeDestructive.RestoreVerify.Failed",
            "SafeDestructive.Emergency.Failed",
            "SafeDestructive.Progress.Total"
        };

        foreach (var language in new[] { "cs", "en" })
        {
            var locale = new LocaleService();
            locale.SetLocale(language);
            foreach (var key in required)
            {
                var value = locale.GetString(key, string.Empty);
                Assert.False(string.IsNullOrWhiteSpace(value), $"{language}:{key}");
                Assert.DoesNotContain("[[", value, StringComparison.Ordinal);
            }
        }
    }
}
