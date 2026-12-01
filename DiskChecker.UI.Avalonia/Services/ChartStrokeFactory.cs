using DiskChecker.Core.Models;
using LiveChartsCore.SkiaSharpView.Painting;
using LiveChartsCore.SkiaSharpView.Painting.Effects;
using SkiaSharp;

namespace DiskChecker.UI.Avalonia.Services;

/// <summary>Translates normalized appearance settings into independent LiveCharts paints.</summary>
internal static class ChartStrokeFactory
{
    internal static SolidColorPaint Create(ChartLineStyle style)
    {
        var paint = new SolidColorPaint(SKColor.Parse(style.Color), (float)style.Width);
        if (style.Pattern == ChartLinePattern.Dashed)
            paint.PathEffect = new DashEffect(new float[] { 9, 5 });
        else if (style.Pattern == ChartLinePattern.Dotted)
            paint.PathEffect = new DashEffect(new float[] { 2, 5 });
        return paint;
    }

    /// <summary>Avalonia shape dashes are measured in stroke-width units.</summary>
    internal static global::Avalonia.Collections.AvaloniaList<double>? LegendDashes(ChartLineStyle style) =>
        style.Pattern switch
        {
            ChartLinePattern.Dashed => new() { 9 / style.Width, 5 / style.Width },
            ChartLinePattern.Dotted => new() { 2 / style.Width, 5 / style.Width },
            _ => null
        };
}
