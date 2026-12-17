using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media;
using DiskChecker.Application.Services;
using DiskChecker.Core.Interfaces;
using DiskChecker.Core.Models;
using DiskChecker.UI.Avalonia.Services;
using DiskChecker.UI.Avalonia.Services.Interfaces;
using DiskChecker.UI.Avalonia.ViewModels;
using NSubstitute;
using Xunit;

namespace DiskChecker.Tests;

public sealed class ChartAppearanceEditorTests
{
    [Fact]
    public void PalettePickAndHexEntryUpdatePreviewAndNotify()
    {
        var editor = new SettingsViewModel.ChartStyleEditor();
        var changed = new System.Collections.Generic.List<string>();
        editor.PropertyChanged += (_, e) => changed.Add(e.PropertyName ?? string.Empty);

        editor.SelectedPaletteColor = editor.PaletteColors.Single(c => c.Hex == "#329BEB");

        Assert.Equal("#329BEB", editor.Color);
        Assert.Equal("#329BEB", editor.SelectedPaletteColor?.Hex);
        var brush = Assert.IsType<SolidColorBrush>(editor.PreviewBrush);
        Assert.Equal(Color.Parse("#329BEB"), brush.Color);
        Assert.Contains(nameof(SettingsViewModel.ChartStyleEditor.PreviewBrush), changed);

        editor.Color = "#AB47BC";
        Assert.Equal("#AB47BC", editor.SelectedPaletteColor?.Hex);
        editor.Color = "#123456";
        Assert.Null(editor.SelectedPaletteColor);
        Assert.Equal(Color.Parse("#123456"), Assert.IsType<SolidColorBrush>(editor.PreviewBrush).Color);
    }

    [Fact]
    public void WidthAndPatternPreviewAreBoundedAndMatchPattern()
    {
        var editor = new SettingsViewModel.ChartStyleEditor();

        editor.Width = "12";
        Assert.Equal(8d, editor.PreviewThickness);
        editor.Width = "0.5";
        Assert.Equal(1d, editor.PreviewThickness);
        editor.Width = "invalid";
        Assert.Equal(2d, editor.PreviewThickness);

        editor.PatternIndex = 0;
        Assert.Empty(editor.PreviewDashArray);
        editor.PatternIndex = 1;
        Assert.Equal(new[] { 6d, 4d }, editor.PreviewDashArray.ToArray());
        editor.PatternIndex = 2;
        Assert.Equal(new[] { 1d, 3d }, editor.PreviewDashArray.ToArray());
    }

    [Fact]
    public async Task SavePersistsPaletteAppearanceAndResetOnlyRevertsDraft()
    {
        string directory = Directory.CreateTempSubdirectory("dc-chart-appearance-").FullName;
        try
        {
            var settings = new SettingsService(directory);
            var smtp = Substitute.For<IEmailSettingsService>();
            smtp.GetAsync(Arg.Any<CancellationToken>())
                .Returns(Task.FromResult(new EmailSettings()));
            var vm = new SettingsViewModel(settings, Substitute.For<IDialogService>(),
                Substitute.For<IBackupService>(), new LocaleService(), Substitute.For<IDiskCacheService>(),
                Substitute.For<INavigationService>(), smtp, Substitute.For<IEmailSender>());

            vm.SeekStyle.SelectedPaletteColor = vm.SeekStyle.PaletteColors.Single(c => c.Hex == "#AB47BC");
            vm.SeekStyle.Width = "5";
            vm.SeekStyle.PatternIndex = 2;

            await vm.SaveSettingsCommand.ExecuteAsync(null);

            var persisted = await new SettingsService(directory).GetChartAppearanceAsync();
            Assert.Equal("#AB47BC", persisted.Seek.Color);
            Assert.Equal(5d, persisted.Seek.Width);
            Assert.Equal(ChartLinePattern.Dotted, persisted.Seek.Pattern);

            vm.SeekStyle.Color = "#111111";
            vm.ResetChartAppearanceCommand.Execute(null);

            Assert.Equal(ChartAppearanceSettings.Default.Seek, vm.SeekStyle.Read());
            Assert.Equal("#AB47BC", (await new SettingsService(directory).GetChartAppearanceAsync()).Seek.Color);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }
}
