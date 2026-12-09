using System.Collections.ObjectModel;
using DiskChecker.Core.Interfaces;
using DiskChecker.Core.Services;
using DiskChecker.UI.Avalonia.Services;
using DiskChecker.UI.Avalonia.ViewModels;
using LiveChartsCore.Defaults;
using LiveChartsCore.SkiaSharpView;
using NSubstitute;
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
    [Fact]
    public void LiveDestructiveViewModelSwitchPreservesProgressAndChartSamples()
    {
        var monitor = Substitute.For<IDiskTemperatureMonitor>();
        using var vm = new AbsoluteDestructiveTestViewModel(
            null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, monitor);
        vm.L.SetLocale("cs");
        var phase = vm.Phases[0];
        phase.Status = TestPhaseStatus.Completed;
        phase.ProgressPercent = 100;
        vm.IsTesting = true;
        vm.OverallProgress = 42;
        var series = Assert.IsType<LineSeries<ObservablePoint>>(vm.SanitizeChartSeries[0]);
        var points = Assert.IsType<ObservableCollection<ObservablePoint>>(series.Values);
        points.Add(new ObservablePoint(25, 75));
        vm.CurrentPhasePoints.Add(new ObservablePoint(25, 75));
        Assert.Equal("Příprava", phase.Name);
        vm.L.SetLocale("en");
        Assert.Same(phase, vm.Phases[0]);
        Assert.Equal("Preparation", phase.Name);
        Assert.Equal("Sample", vm.CurrentPhaseXAxes[0].Name);
        Assert.Equal("Progress (%)", vm.SanitizeChartXAxes[0].Name);
        Assert.Equal("Ready", vm.StatusMessage);
        Assert.Equal(42d, vm.OverallProgress);
        Assert.True(vm.IsTesting);
        Assert.Equal(TestPhaseStatus.Completed, phase.Status);
        Assert.Equal(100d, phase.ProgressPercent);
        Assert.Contains(vm.SanitizeChartSeries, x => x is LineSeries<ObservablePoint> line && ReferenceEquals(line.Values, points));
        Assert.Single(points);
        Assert.Single(vm.CurrentPhasePoints);
        vm.L.SetLocale("cs");
        Assert.Equal("Příprava", phase.Name);
        Assert.Equal("Vzorek", vm.CurrentPhaseXAxes[0].Name);
        Assert.Single(points);
    }
}
