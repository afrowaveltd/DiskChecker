using DiskChecker.UI.Avalonia.Services;
using DiskChecker.UI.Avalonia.Views;
using Xunit;

namespace DiskChecker.Tests;

/// <summary>Regression: input dialog has no ViewModel.L indexer.</summary>
public sealed class InputDialogButtonLabelsTests
{
    [Fact]
    public void PacingDialogUsesLocalizedActionLabels()
    {
        var locale = new LocaleService();
        var dialog = new InputDialogViewModel(null!, "Write pacing", "Seconds", "0", locale);

        Assert.Equal(locale.GetString("Common.OK", "OK"), dialog.OkButtonText);
        Assert.Equal(locale.GetString("Common.Cancel", "Cancel"), dialog.CancelButtonText);
        Assert.False(string.IsNullOrWhiteSpace(dialog.OkButtonText));
        Assert.False(string.IsNullOrWhiteSpace(dialog.CancelButtonText));
        Assert.Equal("0", dialog.InputText);
    }

    [Fact]
    public void EnglishLabelsAreResolvedWhenLocaleChanges()
    {
        var locale = new LocaleService();
        locale.SetLocale("en");
        var dialog = new InputDialogViewModel(null!, "Write pacing", "Seconds", "5", locale);

        Assert.Equal(locale.GetString("Common.OK", "OK"), dialog.OkButtonText);
        Assert.Equal(locale.GetString("Common.Cancel", "Cancel"), dialog.CancelButtonText);
        Assert.Equal("5", dialog.InputText);
    }

    [Theory]
    [InlineData("cs")]
    [InlineData("en")]
    public void RecoveryDialogHasThreeExplicitLocalizedActions(string language)
    {
        var locale = new LocaleService();
        locale.SetLocale(language);
        var dialog = new MessageBoxViewModel(null!, "Recovery", "Pending results", DialogType.Recovery, locale);
        Assert.True(dialog.ShowPrimary);
        Assert.True(dialog.ShowNoButton);
        Assert.True(dialog.ShowCancel);
        Assert.Equal(locale.Get("PendingRecovery.Import"), dialog.PrimaryButtonText);
        Assert.Equal(locale.Get("PendingRecovery.Delete"), dialog.NoButtonText);
        Assert.Equal(locale.Get("PendingRecovery.Ignore"), dialog.CancelButtonText);
        Assert.Equal(language == "cs" ? "Ignorovat" : "Ignore", dialog.CancelButtonText);
        Assert.Equal(DiskChecker.UI.Avalonia.Services.Interfaces.RecoveryChoice.Ignore,
            default(DiskChecker.UI.Avalonia.Services.Interfaces.RecoveryChoice));
    }

    [Theory]
    [InlineData("cs", "Uložit")]
    [InlineData("en", "Save")]
    public void UnimportableRecoveryDialogOffersSaveDeleteAndIgnore(string language, string saveLabel)
    {
        var locale = new LocaleService();
        locale.SetLocale(language);
        var dialog = new MessageBoxViewModel(null!, "Recovery", "Unimportable", DialogType.RecoveryArchive, locale);
        Assert.True(dialog.ShowPrimary);
        Assert.True(dialog.ShowNoButton);
        Assert.True(dialog.ShowCancel);
        Assert.Equal(saveLabel, dialog.PrimaryButtonText);
        Assert.Equal(locale.Get("PendingRecovery.Delete"), dialog.NoButtonText);
        Assert.Equal(locale.Get("PendingRecovery.Ignore"), dialog.CancelButtonText);
    }
}
