using System;
using System.Buffers;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Runtime.InteropServices;
using DiskChecker.Core.Interfaces;
using DiskChecker.Core.Models;
using DiskChecker.Core.Services;
using Microsoft.Extensions.Logging;
using SkiaSharp;

namespace DiskChecker.Infrastructure.Services;

/// <summary>
/// Cross-platform service for generating disk certificates and PDFs using SkiaSharp.
/// Works on Windows, Linux, and macOS without native dependencies.
/// </summary>
public partial class CertificateGenerator : ICertificateGenerator
{
    // ──────────────────────────────────────────────
    //  Chart helpers
    // ──────────────────────────────────────────────

    private static (int Count, double Average, double Maximum) CalculateSpeedStats(IReadOnlyList<SpeedSample>? samples)
    {
        if (samples == null || samples.Count == 0)
            return (0, 0, 0);

        var count = 0;
        var sum = 0d;
        var max = 0d;

        foreach (var sample in samples)
        {
            var speed = sample.SpeedMBps;
            if (speed <= 0)
                continue;

            count++;
            sum += speed;
            if (speed > max)
                max = speed;
        }

        return count == 0 ? (0, 0, 0) : (count, sum / count, max);
    }

    /// <summary>
    /// Downsamples speed samples without materializing another full list.
    /// Each output bucket stores the bucket average; very short dips/peaks are
    /// still represented because the max/min metrics are stored separately on
    /// the certificate and are not derived from this chart-only profile.
    /// </summary>
    /// <summary>
    /// Downsamples speed samples in a single pass (no pre-count iteration).
    /// Uses adaptive bucket sizing to produce at most targetPoints values
    /// while preserving stall-related zero-speed samples for the chart.
    /// </summary>
    private static List<double> DownsampleSpeedSamples(IReadOnlyList<SpeedSample>? samples, int targetPoints)
    {
        if (samples == null || samples.Count == 0) return new List<double>();

        // Do not average away a five-second stall! Keep the first, min, max
        // and last point of every spatial bucket, bounded by the PDF budget.
        // Raw, higher-resolution data remains in the session .dat archive.
        var buffer = new DiskChecker.Core.Services.ProgressSpeedSampleBuffer(
            Math.Max(1, targetPoints / DiskChecker.Core.Services.ProgressSpeedSampleBuffer.SamplesPerBucket));
        foreach (var sample in samples)
            buffer.Add(sample);

        return buffer.Samples.Select(p => p.IsStalled ? 0d : p.SpeedMBps).ToList();
    }

    private static List<double> DownsampleSpeeds(IEnumerable<double> speeds, int targetPoints)
    {
        var values = speeds.Where(v => v > 0).ToList();
        if (values.Count == 0) return new List<double>();
        if (values.Count <= targetPoints) return values;

        var result = new List<double>(targetPoints);
        var bucketSize = values.Count / (double)targetPoints;

        for (var i = 0; i < targetPoints; i++)
        {
            var start = (int)Math.Floor(i * bucketSize);
            var end = (int)Math.Floor((i + 1) * bucketSize);
            end = Math.Clamp(end, start + 1, values.Count);

            var sum = 0d;
            var count = 0;
            for (var j = start; j < end; j++) { sum += values[j]; count++; }
            result.Add(count > 0 ? sum / count : values[Math.Min(start, values.Count - 1)]);
        }
        return result;
    }

    /// <summary>
    /// Downsamples stall flags from write+read samples without creating a combined list.
    /// Iterates through write then read samples using an index-based approach to avoid
    /// materializing the concatenation (which doubled memory for large datasets).
    /// IMPORTANT: Phase transitions naturally have a gap; only flag samples explicitly
    /// marked as stalled by the I/O monitor.
    /// </summary>
    private static List<bool> DownsampleStalls(List<SpeedSample> writeSamples, List<SpeedSample> readSamples, int targetPoints)
    {
        var totalCount = (writeSamples?.Count ?? 0) + (readSamples?.Count ?? 0);
        if (totalCount == 0) return new List<bool>();

        var result = new List<bool>(targetPoints);
        var bucketSize = Math.Max(1, totalCount / targetPoints);

        for (var i = 0; i < targetPoints && i * bucketSize < totalCount; i++)
        {
            var start = i * bucketSize;
            var end = Math.Min(start + bucketSize, totalCount);
            var stalled = false;

            for (var j = start; j < end; j++)
            {
                var sample = j < writeSamples!.Count
                    ? writeSamples[j]
                    : readSamples![j - writeSamples.Count];
                if (sample.IsStalled)
                {
                    stalled = true;
                    break;
                }
            }
            result.Add(stalled);
        }
        return result;
    }

    /// <summary>
    /// Returns true if the certificate has four separate sanitization series (pass1 write/read, pass2 write/read).
    /// This is the case for Absolute Destructive Test certificates.
    /// </summary>
    private static bool HasFourSanitizationSeries(DiskCertificate cert)
    {
        return (cert.Sanitize1WritePoints?.Count > 0 || cert.Sanitize1ReadPoints?.Count > 0) &&
               (cert.Sanitize2WritePoints?.Count > 0 || cert.Sanitize2ReadPoints?.Count > 0);
    }

    private static (List<double> Write, List<double> Read) GetProfilePointsForChart(DiskCertificate cert)
    {
        var write = cert.WriteProfilePoints?.ToList() ?? new List<double>();
        var read = cert.ReadProfilePoints?.ToList() ?? new List<double>();

        // Older certificates and some absolute-destructive-test certificates were
        // persisted before chart profile points were stored. In those cases the DB
        // still contains aggregate speeds (Avg/Max, and often sanitize pass 1/2
        // averages), so render an approximate profile instead of showing
        // "Data nejsou k dispozici". This avoids forcing the user to repeat a very
        // long destructive surface write just to regenerate graph points.
        if (write.Count == 0)
        {
            write = BuildFallbackProfile(
                cert.Sanitize1AvgWriteMBps,
                cert.Sanitize2AvgWriteMBps,
                cert.AvgWriteSpeed,
                cert.MaxWriteSpeed);
        }

        if (read.Count == 0)
        {
            read = BuildFallbackProfile(
                cert.Sanitize1AvgReadMBps,
                cert.Sanitize2AvgReadMBps,
                cert.AvgReadSpeed,
                cert.MaxReadSpeed);
        }

        return (write, read);
    }

    private static List<double> BuildFallbackProfile(double? firstPass, double? secondPass, double average, double maximum)
    {
        var values = new List<double>();

        if (firstPass.GetValueOrDefault() > 0)
            values.Add(firstPass!.Value);
        if (secondPass.GetValueOrDefault() > 0)
            values.Add(secondPass!.Value);

        if (values.Count == 0 && average > 0)
        {
            if (maximum > average)
            {
                // Build a small, conservative synthetic curve from aggregates.
                values.Add(average);
                values.Add(maximum);
                values.Add(average);
            }
            else
            {
                values.Add(average);
                values.Add(average);
            }
        }

        if (values.Count == 1)
            values.Add(values[0]);

        return values;
    }

    private static string FormatSpeedForPdf(double value, string notAvailableText)
    {
        return value > 0
            ? value.ToString("F1", CultureInfo.InvariantCulture)
            : notAvailableText;
    }

    private static void DrawProfilePolyline(
        SKCanvas canvas, SKPaint pen, List<double> values, double maxValue,
        float chartX, float chartY, float chartW, float chartH)
    {
        if (values.Count < 2) return;

        try
        {
            using var path = new SKPath();
            float stepX = chartW / (values.Count - 1);

            for (int i = 0; i < values.Count; i++)
            {
                float x = chartX + i * stepX;
                float y = chartY + chartH - (float)(values[i] / maxValue * chartH);
                if (i == 0) path.MoveTo(x, y);
                else path.LineTo(x, y);
            }

            canvas.DrawPath(path, pen);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"DrawProfilePolyline error: {ex.GetType().Name}: {ex.Message}");
        }
    }

    // ──────────────────────────────────────────────
    //  Preview, label, and chart image generation

    public async Task<string?> GenerateAndStoreChartImageAsync(TestSession session, CancellationToken cancellationToken = default)
    {
        if (session.WriteSamples.Count == 0 && session.ReadSamples.Count == 0)
            return null;

        var basePath = await ResolveCertificateBasePathAsync().ConfigureAwait(false);
        if (!Directory.Exists(basePath))
            return null;
        var chartCacheDirectory = Path.Combine(basePath, "ChartCache");
        Directory.CreateDirectory(chartCacheDirectory);
        TryAssignOwnershipToSudoUser(chartCacheDirectory);

        return await Task.Run(() =>
        {
            try
            {
                var fileName = $"chart_{session.SessionId:N}.png";
                var filePath = Path.Combine(chartCacheDirectory, fileName);

                RenderChartImage(session, filePath);
                return filePath;
            }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex, "Failed to generate chart image for session {SessionId}", session.SessionId);
                return null;
            }
        }, cancellationToken).ConfigureAwait(false);
    }

    private static void RenderChartImage(TestSession session, string filePath)
    {
        const int width = 800;
        const int height = 400;

        using var surface = SKSurface.Create(new SKImageInfo(width, height));
        var canvas = surface.Canvas;
        canvas.Clear(SKColors.White);

        using var bgPaint = new SKPaint { Color = new SKColor(248, 250, 252), Style = SKPaintStyle.Fill };
        canvas.DrawRect(0, 0, width, height, bgPaint);

        using var axisPaint = new SKPaint { Color = new SKColor(203, 213, 225), IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1f };
        using var writePaint = new SKPaint { Color = new SKColor(220, 38, 38), IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 2f, StrokeCap = SKStrokeCap.Round };
        using var readPaint = new SKPaint { Color = new SKColor(5, 150, 105), IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 2f, StrokeCap = SKStrokeCap.Round };
        using var font = ResolveFont(14, bold: false);
        using var textPaint = new SKPaint { Color = new SKColor(100, 100, 100), IsAntialias = true };

        float margin = 40;
        float chartW = width - 2 * margin;
        float chartH = height - 2 * margin;

        // Axes
        canvas.DrawLine(margin, margin, margin, height - margin, axisPaint);
        canvas.DrawLine(margin, height - margin, width - margin, height - margin, axisPaint);

        // Preserve zero-speed stalls instead of deleting them from the PDF.
        var writeSamples = session.WriteSamples
            .Where(s => s.SpeedMBps > 0 || s.IsStalled || s.ProgressPercent > 0)
            .OrderBy(s => s.ProgressPercent).ToList();
        var readSamples = session.ReadSamples
            .Where(s => s.SpeedMBps > 0 || s.IsStalled || s.ProgressPercent > 0)
            .OrderBy(s => s.ProgressPercent).ToList();
        var maxSpeed = Math.Max(
            writeSamples.Count > 0 ? writeSamples.Max(s => s.SpeedMBps) : 0,
            readSamples.Count > 0 ? readSamples.Max(s => s.SpeedMBps) : 0);
        if (maxSpeed <= 0) maxSpeed = 1;

        void DrawLine(List<SpeedSample> samples, SKPaint paint)
        {
            if (samples.Count < 2) return;
            using var path = new SKPath();
            var hasSpatialProgress = samples[^1].ProgressPercent - samples[0].ProgressPercent > 0.001;
            for (int i = 0; i < samples.Count; i++)
            {
                var ratio = hasSpatialProgress
                    ? Math.Clamp(samples[i].ProgressPercent, 0d, 100d) / 100d
                    : i / (double)(samples.Count - 1);
                float x = margin + (float)(ratio * chartW);
                float y = height - margin - (float)((samples[i].IsStalled ? 0d : samples[i].SpeedMBps) / maxSpeed * chartH);
                if (i == 0) path.MoveTo(x, y);
                else path.LineTo(x, y);
            }
            canvas.DrawPath(path, paint);
        }

        DrawLine(writeSamples, writePaint);
        DrawLine(readSamples, readPaint);

        // Labels
        DrawText(canvas, $"{maxSpeed:F0} MB/s", margin - 30, margin, font, textPaint);
        DrawText(canvas, "0", margin - 10, height - margin, font, textPaint);

        using var image = surface.Snapshot();
        using var data = image.Encode(SKEncodedImageFormat.Png, 90);
        using var fs = File.OpenWrite(filePath);
        data.SaveTo(fs);
        TryAssignOwnershipToSudoUser(filePath);
    }

    public Task<string?> EnsureChartImageAsync(TestSession session, CancellationToken cancellationToken = default)
    {
        // Check if chart image already exists
        if (!string.IsNullOrWhiteSpace(session.ChartImagePath) && File.Exists(session.ChartImagePath))
            return Task.FromResult<string?>(session.ChartImagePath);

        // Generate new chart image
        return GenerateAndStoreChartImageAsync(session, cancellationToken);
    }

    public async Task<string> GenerateLabelAsync(DiskCertificate certificate)
    {
        ArgumentNullException.ThrowIfNull(certificate);
        var basePath = await ResolveCertificateBasePathAsync().ConfigureAwait(false);
        if (!Directory.Exists(basePath))
            throw new DirectoryNotFoundException($"Certificate destination is unavailable: {basePath}");
        var labelsDirectory = Path.Combine(basePath, "Labels");
        Directory.CreateDirectory(labelsDirectory);
        TryAssignOwnershipToSudoUser(labelsDirectory);

        return await Task.Run(() =>
        {
            if (string.IsNullOrWhiteSpace(certificate.CertificateNumber))
                certificate.CertificateNumber = $"TMP-{DateTime.UtcNow:yyyyMMddHHmmss}";

            var safeSerial = SanitizeFileName(certificate.SerialNumber ?? "NOSN");
            var datePart = certificate.GeneratedAt.ToString("yyyyMMdd");
            var fileName = $"{safeSerial}_{datePart}_label.png";
            var filePath = Path.Combine(labelsDirectory, fileName);

            const int labelWidth = 600;
            const int labelHeight = 300;

            using var surface = SKSurface.Create(new SKImageInfo(labelWidth, labelHeight));
            var canvas = surface.Canvas;
            canvas.Clear(SKColors.White);

            using var titleFont = ResolveFont(24, bold: true);
            using var valueFont = ResolveFont(14, bold: false);
            using var gradeFont = ResolveFont(64, bold: true);
            using var smallFont = ResolveFont(14, bold: false);
            using var chartLabelFont = ResolveFont(13, bold: false);

            using var textPaint = new SKPaint { Color = SKColors.Black, IsAntialias = true };
            using var accentPaint = new SKPaint { Color = new SKColor(15, 76, 129), IsAntialias = true };
            using var borderPaint = new SKPaint { Color = new SKColor(210, 215, 223), IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 2f };

            var gradeColor = GetGradeColor(certificate.Grade);
            using var gradePaint = new SKPaint { Color = gradeColor, IsAntialias = true };
            using var gradeStrokePaint = new SKPaint { Color = gradeColor, IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 4f };

            // Border
            canvas.DrawRect(10, 10, labelWidth - 20, labelHeight - 20, borderPaint);

            // Title
            DrawText(canvas, _locale?.GetString("CertificatePdf.Label.Title", "CERTIFIKÁT KVALITY DISKU") ?? "CERTIFIKÁT KVALITY DISKU", 20, 20, titleFont, accentPaint);

            // Info
            DrawText(canvas, string.Format(_locale?.GetString("CertificatePdf.Label.Model", "Model: {0}") ?? "Model: {0}", certificate.DiskModel), 20, 60, valueFont, textPaint);
            DrawText(canvas, string.Format(_locale?.GetString("CertificatePdf.Label.SerialNumber", "S/N: {0}") ?? "S/N: {0}", certificate.SerialNumber), 20, 84, valueFont, textPaint);
            DrawText(canvas, string.Format(_locale?.GetString("CertificatePdf.Label.Capacity", "Kapacita: {0}") ?? "Kapacita: {0}", certificate.Capacity), 20, 108, valueFont, textPaint);
            DrawText(canvas, string.Format(_locale?.GetString("CertificatePdf.Label.GradeScore", "Známka: {0}  |  Skóre: {1:F0}/100") ?? "Známka: {0}  |  Skóre: {1:F0}/100", certificate.Grade, certificate.Score), 20, 132, valueFont, textPaint);
            DrawText(canvas, string.Format(_locale?.GetString("CertificatePdf.Label.Date", "Datum: {0}") ?? "Datum: {0}", certificate.GeneratedAt.ToString("dd.MM.yyyy HH:mm")), 20, 156, valueFont, textPaint);

            // Grade seal
            float sealX = labelWidth - 160;
            float sealY = 40;
            float sealSize = 100f;

            var gradeText = certificate.Grade;
            float gradeTextWidth = gradeFont.MeasureText(gradeText);
            float gradeX = sealX + (sealSize - gradeTextWidth) / 2f;
            // Center vertically: DrawText adds font.Size, so we subtract it here
            float gradeY = sealY + (sealSize - gradeFont.Size) / 2f;
            DrawText(canvas, gradeText, gradeX, gradeY, gradeFont, gradePaint);

            // Footer
            DrawText(canvas, string.Format(_locale?.GetString("CertificatePdf.Label.Footer", "DiskChecker v1.0 | {0}") ?? "DiskChecker v1.0 | {0}", certificate.CertificateNumber), 20, labelHeight - 30, smallFont, textPaint);

            using var image = surface.Snapshot();
            using var data = image.Encode(SKEncodedImageFormat.Png, 90);
            using var fs = File.OpenWrite(filePath);
            data.SaveTo(fs);
            TryAssignOwnershipToSudoUser(filePath);

            if (_logger?.IsEnabled(LogLevel.Information) == true)
                _logger.LogInformation("Certificate label saved: {Path}", filePath);
            return filePath;
        });
    }

    private static List<double> DownsampleTemperatures(IReadOnlyList<TemperatureSample> samples, int targetPoints)
    {
        if (samples.Count <= targetPoints)
            return samples.Select(s => (double)s.TemperatureCelsius).ToList();

        var result = new List<double>(targetPoints);
        var bucketSize = samples.Count / (double)targetPoints;

        for (var i = 0; i < targetPoints; i++)
        {
            var start = (int)Math.Floor(i * bucketSize);
            var end = (int)Math.Floor((i + 1) * bucketSize);
            end = Math.Clamp(end, start + 1, samples.Count);

            var sum = 0;
            var count = 0;
            for (var j = start; j < end; j++) { sum += samples[j].TemperatureCelsius; count++; }
            result.Add(count > 0 ? sum / (double)count : samples[Math.Min(start, samples.Count - 1)].TemperatureCelsius);
        }
        return result;
    }

    private static string SanitizeFileName(string input)
    {
        if (string.IsNullOrWhiteSpace(input)) return "NOSN";

        var invalid = Path.GetInvalidFileNameChars();
        var sanitized = new System.Text.StringBuilder(input.Length);
        foreach (var c in input)
        {
            if (Array.IndexOf(invalid, c) >= 0)
                sanitized.Append('_');
            else
                sanitized.Append(c);
        }

        var result = sanitized.ToString().Trim();
        return string.IsNullOrWhiteSpace(result) ? "NOSN" : result;
    }
}
