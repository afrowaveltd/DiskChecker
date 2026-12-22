using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using DiskChecker.Application.Services;
using DiskChecker.Core.Interfaces;
using DiskChecker.Core.Models;
using DiskChecker.UI.Avalonia.Services.Interfaces;
using DiskChecker.UI.Avalonia.ViewModels;
using LiveChartsCore.Defaults;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using SkiaSharp;
using Xunit;

namespace DiskChecker.Tests;

public sealed class SeekChartAppearanceTests
{
    private static SeekTestViewModel CreateViewModel(ISettingsService settings)
    {
        var selected = Substitute.For<ISelectedDiskService>();
        var drive = new CoreDriveInfo
        {
            Path = "/dev/test-fixture", Name = "Test disk", TotalSize = 1024 * 1024, SupportsSmart = false
        };
        selected.SelectedDisk.Returns(drive);
        var executor = Substitute.For<ISeekTestExecutor>();
        executor.GetRecommendation(Arg.Any<SmartaData?>(), Arg.Any<long>(), Arg.Any<bool>())
            .Returns(new SeekTestRecommendation { RecommendedSeekCount = 3, MaxSafeSeekCount = 10000 });
        executor.ExecuteAsync(Arg.Any<SeekTestRequest>(), Arg.Any<Action<SeekTestProgress>?>(), Arg.Any<System.Threading.CancellationToken>())
            .Returns(Task.FromResult(new SeekTestResult
            {
                IsCompleted = false, SeekCount = 3, AverageLatencyMs = 2, MinLatencyMs = 1, MaxLatencyMs = 3,
                Samples = new List<SeekLatencySample>
                {
                    new() { Index = 1, LatencyMs = 1 }, new() { Index = 2, LatencyMs = 2 }, new() { Index = 3, LatencyMs = 3 }
                }
            }));
        return new SeekTestViewModel(Substitute.For<INavigationService>(), selected, Substitute.For<IDialogService>(),
            settings, Substitute.For<IDiskCacheService>(),
            new SeekTestService(Substitute.For<ISmartaProvider>(), executor, NullLogger<SeekTestService>.Instance),
            Substitute.For<ICertificateGenerator>(), Substitute.For<IDiskCardRepository>(), null!)
        { SelectedDrive = drive, SelectedSeekCount = 3, MaxSafeSeekCount = 10000 };
    }

    [Fact]
    public async Task SeekChartsUseConfiguredSeekStyleForLiveLineAndNormalPoints()
    {
        var settings = Substitute.For<ISettingsService>();
        var style = new ChartLineStyle("#AB47BC", 5, ChartLinePattern.Dotted);
        settings.GetChartAppearanceAsync().Returns(Task.FromResult(ChartAppearanceSettings.Default with { Seek = style }));
        var vm = CreateViewModel(settings);

        await vm.ReloadChartAppearanceAsync();
        var preview = vm.CreateLiveSeekLine();
        var previewStroke = Assert.IsType<SolidColorPaint>(preview.Stroke);
        Assert.Equal(SKColor.Parse(style.Color), previewStroke.Color);
        Assert.Equal((float)style.Width, previewStroke.StrokeThickness);
        Assert.NotNull(previewStroke.PathEffect);

        await vm.StartTestCommand.ExecuteAsync(null);

        var live = Assert.IsType<LineSeries<ObservablePoint>>(Assert.Single(vm.LatencySeries));
        var liveStroke = Assert.IsType<SolidColorPaint>(live.Stroke);
        Assert.Equal(SKColor.Parse(style.Color), liveStroke.Color);
        Assert.Equal((float)style.Width, liveStroke.StrokeThickness);
        Assert.NotNull(liveStroke.PathEffect);

        var normal = vm.FinalLatencySeries.OfType<LineSeries<ObservablePoint>>()
            .Single(series => series.Values is IEnumerable<ObservablePoint> points &&
                              points.Count() == 3 && series.GeometrySize == 5);
        var normalFill = Assert.IsType<SolidColorPaint>(normal.GeometryFill);
        Assert.Equal(SKColor.Parse(style.Color), normalFill.Color.WithAlpha(255));
        var normalStroke = Assert.IsType<SolidColorPaint>(normal.GeometryStroke);
        Assert.Equal(SKColor.Parse(style.Color), normalStroke.Color);
    }

    [Fact]
    public async Task InvalidSeekStyleFallsBackToDefaultSolidLine()
    {
        var settings = Substitute.For<ISettingsService>();
        settings.GetChartAppearanceAsync().Returns(Task.FromResult(ChartAppearanceSettings.Default with
        {
            Seek = new ChartLineStyle("bad", 99, ChartLinePattern.Solid)
        }));
        var vm = CreateViewModel(settings);

        await vm.ReloadChartAppearanceAsync();
        var line = vm.CreateLiveSeekLine();
        var stroke = Assert.IsType<SolidColorPaint>(line.Stroke);

        Assert.Equal(SKColor.Parse(ChartAppearanceSettings.Default.Seek.Color), stroke.Color);
        Assert.Equal((float)ChartAppearanceSettings.Default.Seek.Width, stroke.StrokeThickness);
        Assert.Null(stroke.PathEffect);
    }
}
