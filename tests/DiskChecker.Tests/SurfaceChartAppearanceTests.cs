using DiskChecker.Core.Interfaces;
using DiskChecker.Core.Models;
using DiskChecker.UI.Avalonia.ViewModels;
using LiveChartsCore.Defaults;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using NSubstitute;
using SkiaSharp;
using Xunit;

namespace DiskChecker.Tests;

public sealed class SurfaceChartAppearanceTests
{
    private static SurfaceTestViewModel CreateViewModel(ISettingsService settings) =>
        new(null!, null!, null!, settings, null!, null!, null!, null!, null!, null!, null!);

    private static SolidColorPaint PaintFor(SurfaceTestViewModel vm, bool write)
    {
        var values = write ? vm.WriteSeriesValues : vm.ReadSeriesValues;
        var line = Assert.Single(vm.SpeedSeries.OfType<LineSeries<ObservablePoint>>(),
            series => ReferenceEquals(series.Values, values));
        return Assert.IsType<SolidColorPaint>(line.Stroke);
    }

    private static void AssertPaint(ChartLineStyle expected, SolidColorPaint actual)
    {
        Assert.Equal(SKColor.Parse(expected.Color), actual.Color);
        Assert.Equal(expected.Width, (double)actual.StrokeThickness);
        Assert.Equal(expected.Pattern != ChartLinePattern.Solid, actual.PathEffect != null);
    }

    [Fact]
    public async Task SanitizationUsesConfiguredActiveAndReferenceStylesWithoutLosingSamples()
    {
        var settings = Substitute.For<ISettingsService>();
        var custom = new ChartAppearanceSettings(
            new("#DDAABB", 5, ChartLinePattern.Dotted),
            new("#112233", 2, ChartLinePattern.Dashed),
            new("#99EEFF", 4, ChartLinePattern.Solid),
            new("#334455", 1, ChartLinePattern.Dotted),
            ChartAppearanceSettings.Default.Seek);
        settings.GetChartAppearanceAsync().Returns(Task.FromResult(custom));

        using var vm = CreateViewModel(settings);
        await vm.ReloadChartAppearanceAsync();
        vm.IsTesting = true;
        AssertPaint(custom.ActiveWrite, PaintFor(vm, true));
        AssertPaint(custom.PreviousRead, PaintFor(vm, false));
        Assert.True(PaintFor(vm, true).ZIndex > PaintFor(vm, false).ZIndex);
        Assert.Same(vm.WriteSeriesValues, Assert.IsType<LineSeries<ObservablePoint>>(vm.SpeedSeries[^1]).Values);
        vm.WriteSeriesValues.Add(new ObservablePoint(50, 125));
        vm.CurrentPhase = 1;
        vm.ReadSeriesValues.Add(new ObservablePoint(50, 125));

        AssertPaint(custom.PreviousWrite, PaintFor(vm, true));
        AssertPaint(custom.ActiveRead, PaintFor(vm, false));
        Assert.True(PaintFor(vm, false).ZIndex > PaintFor(vm, true).ZIndex);
        Assert.Same(vm.ReadSeriesValues, Assert.IsType<LineSeries<ObservablePoint>>(vm.SpeedSeries[^1]).Values);
        Assert.Equal(custom.PreviousWrite.Width, vm.WriteChartWidth);
        Assert.Equal(custom.ActiveRead.Width, vm.ReadChartWidth);
        Assert.Single(vm.WriteSeriesValues);
        Assert.Single(vm.ReadSeriesValues);

        vm.IsTesting = false;
        AssertPaint(custom.PreviousWrite, PaintFor(vm, true));
        AssertPaint(custom.PreviousRead, PaintFor(vm, false));
        Assert.Single(vm.WriteSeriesValues);
        Assert.Single(vm.ReadSeriesValues);
    }

    [Fact]
    public async Task ReadOnlyPhaseDoesNotShowWriteLegendOrInventWriteSamples()
    {
        var settings = Substitute.For<ISettingsService>();
        var defaults = ChartAppearanceSettings.Default;
        settings.GetChartAppearanceAsync().Returns(Task.FromResult(defaults));
        using var vm = CreateViewModel(settings);

        await vm.ReloadChartAppearanceAsync();
        vm.CurrentPhase = 1;
        vm.IsTesting = true;
        vm.ReadSeriesValues.Add(new ObservablePoint(25, 100));

        Assert.False(vm.ShowWriteChartLegend);
        Assert.True(vm.ShowReadChartLegend);
        Assert.Empty(vm.WriteSeriesValues);
        AssertPaint(defaults.ActiveRead, PaintFor(vm, false));
        vm.IsTesting = false;
        Assert.False(vm.ShowWriteChartLegend);
        Assert.True(vm.ShowReadChartLegend);
    }

    [Fact]
    public async Task ReloadUsesLatestSettingsAndInvalidValuesFallBackToDefaults()
    {
        var settings = Substitute.For<ISettingsService>();
        var defaults = ChartAppearanceSettings.Default;
        using var vm = CreateViewModel(settings);
        vm.CurrentPhase = 1;
        vm.IsTesting = true;
        settings.GetChartAppearanceAsync().Returns(Task.FromResult(defaults with
        {
            ActiveRead = new("#010203", 6, ChartLinePattern.Dashed)
        }));
        await vm.ReloadChartAppearanceAsync();
        AssertPaint(new("#010203", 6, ChartLinePattern.Dashed), PaintFor(vm, false));

        settings.GetChartAppearanceAsync().Returns(Task.FromResult(defaults with
        {
            ActiveRead = new("bad", 99, ChartLinePattern.Solid)
        }));
        await vm.ReloadChartAppearanceAsync();
        AssertPaint(defaults.ActiveRead, PaintFor(vm, false));
    }
}
