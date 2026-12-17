using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DiskChecker.TUI.Services;
using Xunit;

namespace DiskChecker.Tui.Tests;

public sealed class TuiLiveChartTests
{
    [Fact]
    public void RingBufferKeepsBoundedWindowInChronologicalOrder()
    {
        var series = new TuiLiveSeries(capacity: 3);
        series.Add(1);
        series.Add(2);
        series.Add(3);
        series.Add(4);
        series.Add(5);

        Assert.Equal(3, series.Count);
        Assert.Equal(new double?[] { 3, 4, 5 }, series.Snapshot());
    }

    [Fact]
    public void MissingAndNonFiniteSamplesStayNull()
    {
        var series = new TuiLiveSeries(capacity: 10);
        series.Add(null);
        series.Add(12.5);
        series.Add(double.NaN);
        series.Add(double.PositiveInfinity);
        series.Add(20);

        var snapshot = series.Snapshot();

        Assert.Equal(5, snapshot.Count);
        Assert.Null(snapshot[0]);
        Assert.Equal(12.5, snapshot[1]);
        Assert.Null(snapshot[2]);
        Assert.Null(snapshot[3]);
        Assert.Equal(20, snapshot[4]);
        Assert.Equal(2, series.RealSampleCount);
    }

    [Fact]
    public void DownsamplingIsBoundedAndPreservesFirstAndLast()
    {
        var series = new TuiLiveSeries(capacity: 1000);
        for (int i = 0; i < 1000; i++) series.Add(i);

        var snapshot = series.Snapshot(maxPoints: 20);

        Assert.Equal(20, snapshot.Count);
        Assert.Equal(0, snapshot[0]);
        Assert.Equal(999, snapshot[^1]);
        Assert.True(snapshot.Zip(snapshot.Skip(1), (a, b) => a <= b).All(x => x));
    }

    [Fact]
    public async Task ConcurrentMeasurementWritersAndRenderSnapshotsStayBounded()
    {
        var series = new TuiLiveSeries(capacity: 64);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        var writers = Enumerable.Range(0, 4).Select(writer => Task.Run(() =>
        {
            int value = writer;
            while (!cts.IsCancellationRequested)
            {
                series.Add(value++ % 2 == 0 ? null : value);
            }
        })).ToArray();
        var reader = Task.Run(() =>
        {
            int snapshots = 0;
            while (!cts.IsCancellationRequested)
            {
                var snapshot = series.Snapshot(maxPoints: 16);
                Assert.True(snapshot.Count <= 16);
                snapshots++;
            }
            return snapshots;
        });

        await Task.WhenAll(writers);
        int reads = await reader;
        Assert.True(reads > 0);
        Assert.InRange(series.Count, 0, 64);
    }

    [Fact]
    public void SparklineRendersGapsForMissingSamplesWithoutInventingZero()
    {
        var unicode = TuiSparkline.Render(new double?[] { 0, null, 10 }, width: 3, unicode: true);
        var ascii = TuiSparkline.Render(new double?[] { 0, null, 10 }, width: 3, unicode: false);

        Assert.Equal(3, unicode.Length);
        Assert.Equal("▁ █", unicode);
        Assert.Equal(". #", ascii);
    }

    [Fact]
    public void SparklineReturnsNAWhenNoRealSampleExists()
    {
        Assert.Equal("N/A", TuiSparkline.Render(Array.Empty<double?>(), 10, true));
        Assert.Equal("N/A", TuiSparkline.Render(new double?[] { null, null }, 10, true));
        Assert.Equal("N/A", TuiSparkline.Render(new double?[] { double.NaN }, 10, false));
    }

    [Fact]
    public void SparklinePadsWidthAndHandlesWideSeries()
    {
        var flat = TuiSparkline.Render(new double?[] { 42, 42 }, width: 8, unicode: false);
        var wide = TuiSparkline.Render(Enumerable.Range(0, 200).Select(i => (double?)i).ToList(), width: 20, unicode: true);

        Assert.Equal(8, flat.Length);
        Assert.All(flat, c => Assert.Equal('=', c));
        Assert.Equal(20, wide.Length);
        Assert.DoesNotContain(' ', wide);
    }
}
