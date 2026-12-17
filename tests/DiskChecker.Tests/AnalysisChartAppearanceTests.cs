using System.Collections.ObjectModel;
using System.Threading.Tasks;
using DiskChecker.Core.Interfaces;
using DiskChecker.Core.Models;
using DiskChecker.Core.Services;
using DiskChecker.UI.Avalonia.Services.Interfaces;
using DiskChecker.UI.Avalonia.ViewModels;
using NSubstitute;
using Xunit;

namespace DiskChecker.Tests;

public sealed class AnalysisChartAppearanceTests
{
    private static AnalysisViewModel CreateViewModel(ISettingsService settings) =>
        new(Substitute.For<IDialogService>(), Substitute.For<ITestAnalysisDataService>(),
            Substitute.For<IDiskCardRepository>(), settings,
            new SmartTrendService(Substitute.For<IDiskCardRepository>()));

    [Fact]
    public async Task AnalysisUsesCompletedWriteReadAndSeekStyles()
    {
        var settings = Substitute.For<ISettingsService>();
        var custom = new ChartAppearanceSettings(
            ChartAppearanceSettings.Default.ActiveWrite,
            new ChartLineStyle("#112233", 1.5, ChartLinePattern.Dashed),
            ChartAppearanceSettings.Default.ActiveRead,
            new ChartLineStyle("#334455", 2, ChartLinePattern.Dotted),
            new ChartLineStyle("#DDAABB", 5, ChartLinePattern.Solid));
        settings.GetChartAppearanceAsync().Returns(Task.FromResult(custom));
        var vm = CreateViewModel(settings);

        await vm.ReloadChartAppearanceAsync();

        var writeBrush = Assert.IsType<Avalonia.Media.SolidColorBrush>(vm.WriteChartBrush);
        Assert.Equal(Avalonia.Media.Color.Parse("#112233"), writeBrush.Color);
        Assert.Equal(1.5, vm.WriteChartWidth);
        Assert.NotNull(vm.WriteChartDashes);

        var readBrush = Assert.IsType<Avalonia.Media.SolidColorBrush>(vm.ReadChartBrush);
        Assert.Equal(Avalonia.Media.Color.Parse("#334455"), readBrush.Color);
        Assert.Equal(2, vm.ReadChartWidth);
        Assert.NotNull(vm.ReadChartDashes);

        var seekBrush = Assert.IsType<Avalonia.Media.SolidColorBrush>(vm.SeekChartBrush);
        Assert.Equal(Avalonia.Media.Color.Parse("#DDAABB"), seekBrush.Color);
        Assert.Equal(5, vm.SeekChartWidth);
        Assert.Null(vm.SeekChartDashes);
    }

    [Fact]
    public async Task InvalidAnalysisStylesFallBackToDefaults()
    {
        var settings = Substitute.For<ISettingsService>();
        settings.GetChartAppearanceAsync().Returns(Task.FromResult(ChartAppearanceSettings.Default with
        {
            PreviousWrite = new ChartLineStyle("bad", 99, ChartLinePattern.Solid),
            Seek = new ChartLineStyle("#12345", 0, ChartLinePattern.Solid)
        }));
        var vm = CreateViewModel(settings);

        await vm.ReloadChartAppearanceAsync();

        var writeBrush = Assert.IsType<Avalonia.Media.SolidColorBrush>(vm.WriteChartBrush);
        Assert.Equal(Avalonia.Media.Color.Parse(ChartAppearanceSettings.Default.PreviousWrite.Color), writeBrush.Color);
        Assert.Equal(ChartAppearanceSettings.Default.PreviousWrite.Width, vm.WriteChartWidth);
        var seekBrush = Assert.IsType<Avalonia.Media.SolidColorBrush>(vm.SeekChartBrush);
        Assert.Equal(Avalonia.Media.Color.Parse(ChartAppearanceSettings.Default.Seek.Color), seekBrush.Color);
    }
}
