using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DiskChecker.Application.Services;
using DiskChecker.Core.Interfaces;
using DiskChecker.Core.Localization;
using DiskChecker.Core.Models;
using DiskChecker.UI.Avalonia.Services;
using DiskChecker.UI.Avalonia.Services.Interfaces;
using DiskChecker.UI.Avalonia.ViewModels;
using NSubstitute;
using Xunit;

namespace DiskChecker.Tests;

public sealed class LanguageCatalogTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("dc-languages-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_directory, recursive: true); }
        catch (IOException) { }
    }

    private void WriteLocale(string code, string json = "{\"Common.OK\":\"OK\"}")
    {
        File.WriteAllText(Path.Combine(_directory, code + ".json"), json);
    }

    private void WriteMetadata(string json) =>
        File.WriteAllText(Path.Combine(_directory, LanguageCatalog.MetadataFileName), json);

    [Fact]
    public void DiscoversDictionariesUsingLanguagesMetadataAndExcludesMetadataFile()
    {
        WriteLocale("cs");
        WriteLocale("en");
        WriteLocale("ar");
        WriteLocale("zz");
        WriteMetadata("""
        [
          {"code":"ar","name":"Arabic","native":"العربية","rtl":1},
          {"code":"cs","name":"Czech","native":"Česky"},
          {"code":"en","name":"English","native":"English"},
          {"code":"de","name":"German","native":"Deutsch"},
          {"code":"zz_","name":"bad","native":"bad"}
        ]
        """);

        var languages = LanguageCatalog.DiscoverAvailable(_directory);

        Assert.Equal(new[] { "cs", "en", "ar", "zz" }, languages.Select(l => l.Code));
        Assert.DoesNotContain(languages, l => l.Code == "languages");
        var arabic = Assert.Single(languages, l => l.Code == "ar");
        Assert.Equal("العربية", arabic.NativeName);
        Assert.True(arabic.IsRightToLeft);
        Assert.False(Assert.Single(languages, l => l.Code == "cs").IsRightToLeft);
        Assert.Equal("zz", Assert.Single(languages, l => l.Code == "zz").NativeName);
        Assert.True(LanguageCatalog.IsRightToLeft(_directory, "ar"));
        Assert.False(LanguageCatalog.IsRightToLeft(_directory, "cs"));
        Assert.Equal("العربية", LanguageCatalog.GetNativeName(_directory, "ar"));
    }

    [Fact]
    public void MissingOrMalformedMetadataFallsBackSafely()
    {
        WriteLocale("cs");
        WriteLocale("ar");
        WriteMetadata("not valid json");

        var languages = LanguageCatalog.DiscoverAvailable(_directory);

        Assert.Equal(new[] { "cs", "ar" }, languages.Select(l => l.Code));
        Assert.True(Assert.Single(languages, l => l.Code == "ar").IsRightToLeft);

        WriteMetadata("{\"not\":\"an array\"}");
        Assert.Contains("ar", LanguageCatalog.DiscoverAvailable(_directory).Select(l => l.Code));
        Assert.False(LanguageCatalog.IsRightToLeft(_directory, "cs"));
    }

    [Fact]
    public void LocaleServiceUsesDiscoveredLanguagesAndRtlFlag()
    {
        WriteLocale("cs", "{\"Common.OK\":\"OK\"}");
        WriteLocale("en", "{\"Common.OK\":\"OK-EN\"}");
        WriteLocale("ar", "{\"Common.OK\":\"موافق\"}");
        WriteMetadata("""
        [
          {"code":"cs","name":"Czech","native":"Česky"},
          {"code":"en","name":"English","native":"English"},
          {"code":"ar","name":"Arabic","native":"العربية","rtl":1}
        ]
        """);

        var locale = new LocaleService(_directory);

        Assert.Equal(new[] { "cs", "en", "ar" }, locale.GetAvailableLocales());
        Assert.DoesNotContain("languages", locale.GetAvailableLocales());
        Assert.Equal("العربية (RTL)", locale.GetLanguageDisplayName("ar"));
        Assert.False(locale.IsRightToLeft);

        locale.SetLocale("ar");

        Assert.True(locale.IsRightToLeft);
        Assert.Equal("موافق", locale.Get("Common.OK"));
        Assert.Equal("fallback", locale.GetString("This.Key.Is.Missing", "fallback"));

        locale.SetLocale("cs");
        Assert.False(locale.IsRightToLeft);
        Assert.Equal("OK", locale.Get("Common.OK"));
    }

    [Fact]
    public async Task SettingsViewModelExposesNativeNamesAndRtlForDiscoveredDictionaries()
    {
        WriteLocale("cs", "{\"Common.OK\":\"OK\"}");
        WriteLocale("en", "{\"Common.OK\":\"OK-EN\"}");
        WriteLocale("ar", "{\"Common.OK\":\"موافق\"}");
        WriteMetadata("""
        [
          {"code":"cs","name":"Czech","native":"Česky"},
          {"code":"en","name":"English","native":"English"},
          {"code":"ar","name":"Arabic","native":"العربية","rtl":1}
        ]
        """);

        var settings = new SettingsService(Path.Combine(_directory, "settings"));
        var backup = Substitute.For<IBackupService>();
        backup.GetAvailableBackupsAsync().Returns(Task.FromResult<IEnumerable<IBackupService.BackupInfo>>(
            Array.Empty<IBackupService.BackupInfo>()));
        var smtp = Substitute.For<IEmailSettingsService>();
        smtp.GetAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(new EmailSettings()));
        var vm = new SettingsViewModel(settings, Substitute.For<IDialogService>(), backup,
            new LocaleService(_directory), Substitute.For<IDiskCacheService>(),
            Substitute.For<INavigationService>(), smtp, Substitute.For<IEmailSender>());

        Assert.Equal(new[] { "cs", "en", "ar" }, vm.AvailableLanguages.Select(l => l.Code));
        var arabic = Assert.Single(vm.AvailableLanguages, l => l.Code == "ar");
        Assert.Equal("العربية (RTL)", arabic.DisplayName);
        Assert.True(arabic.IsRightToLeft);

        vm.SelectedLanguageItem = arabic;
        Assert.Equal("ar", vm.Language);
        vm.Language = "en";
        Assert.Equal("en", vm.SelectedLanguageItem?.Code);

        await settings.SetLanguageAsync("ar");
        Assert.Equal("ar", await settings.GetLanguageAsync());
    }
}
