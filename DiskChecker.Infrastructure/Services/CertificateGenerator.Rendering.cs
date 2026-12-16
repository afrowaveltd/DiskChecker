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
    /// <summary>
    /// Renders the certificate as a JPEG using SkiaSharp (cross-platform).
    /// </summary>
    private Task<byte[]> RenderCertificateJpegAsync(DiskCertificate cert, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(cert);

        return Task.Run(() =>
        {
            using var surface = SKSurface.Create(new SKImageInfo(CertWidth, CertHeight));
            var canvas = surface.Canvas;
            canvas.Clear(SKColors.White);
            cancellationToken.ThrowIfCancellationRequested();

            // Resolve fonts with fallback chain
            using var titleFont = ResolveFont(38, bold: true);
            using var sectionFont = ResolveFont(20, bold: true);
            using var labelFont = ResolveFont(20, bold: true);
            using var valueFont = ResolveFont(16, bold: false);
            using var gradeFont = ResolveFont(120, bold: true);
            using var scoreFont = ResolveFont(24, bold: true);
            using var smallFont = ResolveFont(14, bold: false);
            using var chartLabelFont = ResolveFont(13, bold: false);

            using var textPaint = new SKPaint { Color = SKColors.Black, IsAntialias = true };
            using var mutedPaint = new SKPaint { Color = new SKColor(80, 80, 80), IsAntialias = true };
            using var accentPaint = new SKPaint { Color = new SKColor(15, 76, 129), IsAntialias = true };
            using var panelPaint = new SKPaint { Color = new SKColor(246, 248, 251), IsAntialias = true, Style = SKPaintStyle.Fill };
            using var borderPaint = new SKPaint { Color = new SKColor(210, 215, 223), IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 2f };
            using var writePen = new SKPaint { Color = new SKColor(220, 38, 38), IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 3f, StrokeCap = SKStrokeCap.Round };
            using var readPen = new SKPaint { Color = new SKColor(5, 150, 105), IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 3f, StrokeCap = SKStrokeCap.Round };
            using var axisPen = new SKPaint { Color = new SKColor(203, 213, 225), IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1f };

            var gradeColor = GetGradeColor(cert.Grade);
            using var gradePaint = new SKPaint { Color = gradeColor, IsAntialias = true };
            using var gradeStrokePaint = new SKPaint { Color = gradeColor, IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 6f };

            // Border
            canvas.DrawRect(20, 20, CertWidth - 40, CertHeight - 40, borderPaint);

            // Title
            DrawText(canvas, _locale?.GetString("CertificatePdf.Title", "CERTIFIKÁT KVALITY DISKU") ?? "CERTIFIKÁT KVALITY DISKU", 48, 42, titleFont, accentPaint);
            DrawText(canvas, _locale?.GetString("CertificatePdf.Subtitle", "DiskChecker – Profesionální diagnóza disků") ?? "DiskChecker – Profesionální diagnóza disků", 52, 98, smallFont, mutedPaint);

            // Info panel
            float y = 140;
            canvas.DrawRect(48, y, 760, 300, panelPaint);
            canvas.DrawRect(48, y, 760, 300, borderPaint);

            void DrawLine(string label, string value, int row)
            {
                float yy = y + 18 + row * 34;
                DrawText(canvas, label, 64, yy, labelFont, textPaint);
                float labelWidth = labelFont.MeasureText(label);
                DrawText(canvas, value, 64 + labelWidth + 12, yy, valueFont, textPaint);
            }

            DrawLine(_locale?.GetString("CertificatePdf.Model", "Model:") ?? "Model:", cert.DiskModel, 0);
            DrawLine(_locale?.GetString("CertificatePdf.SerialNumber", "Sériové číslo:") ?? "Sériové číslo:", cert.SerialNumber, 1);
            DrawLine(_locale?.GetString("CertificatePdf.Capacity", "Kapacita:") ?? "Kapacita:", cert.Capacity, 2);
            DrawLine(_locale?.GetString("CertificatePdf.DiskType", "Typ disku:") ?? "Typ disku:", cert.DiskType, 3);
            DrawLine(_locale?.GetString("CertificatePdf.PowerOnHours", "Provozní hodiny:") ?? "Provozní hodiny:", cert.PowerOnHours > 0 ? cert.PowerOnHours.ToString("#,0", CultureInfo.InvariantCulture) : _locale?.GetString("CertificatePdf.NA", "N/A") ?? "N/A", 4);
            DrawLine(_locale?.GetString("CertificatePdf.PowerCycles", "Počet startů:") ?? "Počet startů:", cert.PowerCycles > 0 ? cert.PowerCycles.ToString("#,0", CultureInfo.InvariantCulture) : _locale?.GetString("CertificatePdf.NA", "N/A") ?? "N/A", 5);
            DrawLine(_locale?.GetString("CertificatePdf.CertificateNumber", "Číslo certifikátu:") ?? "Číslo certifikátu:", cert.CertificateNumber, 6);
            DrawLine(_locale?.GetString("CertificatePdf.GeneratedAt", "Vygenerováno:") ?? "Vygenerováno:", cert.GeneratedAt.ToString("dd.MM.yyyy HH:mm"), 7);

            // Grade seal
            canvas.DrawRect(838, y, 350, 300, panelPaint);
            canvas.DrawRect(838, y, 350, 300, borderPaint);
            DrawText(canvas, _locale?.GetString("CertificatePdf.FinalGrade", "KONEČNÁ ZNÁMKA") ?? "KONEČNÁ ZNÁMKA", 926, y + 18, labelFont, textPaint);

            const float sealSize = 150f;
            float sealX = 943f;
            float sealY = y + 78f;

            var gradeText = cert.Grade;
            float gradeTextWidth = gradeFont.MeasureText(gradeText);
            float gradeX = sealX + (sealSize - gradeTextWidth) / 2f;
            // Center vertically: DrawText adds font.Size, so we subtract it here
            // to place baseline correctly for visual centering
            float gradeY = sealY + (sealSize - gradeFont.Size) / 2f;
            DrawText(canvas, gradeText, gradeX, gradeY, gradeFont, gradePaint);

            var scoreText = string.Format(_locale?.GetString("CertificatePdf.Score", "Skóre: {0:F0}/100") ?? "Skóre: {0:F0}/100", cert.Score);
            float scoreWidth = scoreFont.MeasureText(scoreText);
            DrawText(canvas, scoreText, sealX + (sealSize - scoreWidth) / 2f, sealY + sealSize + 8f, scoreFont, textPaint);

            cancellationToken.ThrowIfCancellationRequested();

            // Test results
            y += 330;
            DrawText(canvas, _locale?.GetString("CertificatePdf.TestResults", "Výsledky testu") ?? "Výsledky testu", 48, y, sectionFont, accentPaint);
            y += 34;

            var isSanitizationTest = cert.SanitizationPerformed
                || string.Equals(cert.TestType, TestType.Sanitization.ToString(), StringComparison.OrdinalIgnoreCase)
                || string.Equals(cert.TestType, TestType.AbsoluteDestructive.ToString(), StringComparison.OrdinalIgnoreCase);
            var isSeekTest = cert.SeekAvgLatencyMs.HasValue
                || !string.IsNullOrWhiteSpace(cert.SeekTestSummary)
                || string.Equals(cert.TestType, TestType.Seek.ToString(), StringComparison.OrdinalIgnoreCase)
                || string.Equals(cert.TestType, TestType.AbsoluteDestructive.ToString(), StringComparison.OrdinalIgnoreCase);
            var testResultsHeight = isSanitizationTest || isSeekTest ? 250 : 170;
            var notAvailableText = _locale?.GetString("CertificatePdf.NA", "N/A") ?? "N/A";

            canvas.DrawRect(48, y, CertWidth - 96, testResultsHeight, panelPaint);
            canvas.DrawRect(48, y, CertWidth - 96, testResultsHeight, borderPaint);
            DrawText(canvas, string.Format(_locale?.GetString("CertificatePdf.TestType", "Typ: {0}") ?? "Typ: {0}", cert.TestType), 64, y + 16, valueFont, textPaint);
            DrawText(canvas, string.Format(_locale?.GetString("CertificatePdf.TestDuration", "Doba: {0}") ?? "Doba: {0}", cert.TestDuration.ToString(@"hh\:mm\:ss")), 64, y + 46, valueFont, textPaint);
            DrawText(canvas, string.Format(_locale?.GetString("CertificatePdf.ErrorCount", "Chyby: {0}") ?? "Chyby: {0}", cert.ErrorCount), 64, y + 76, valueFont, textPaint);
            DrawText(canvas, string.Format(_locale?.GetString("CertificatePdf.TemperatureRange", "Teplota: {0}") ?? "Teplota: {0}", cert.TemperatureRange), 64, y + 106, valueFont, textPaint);
            DrawText(canvas, string.Format(_locale?.GetString("CertificatePdf.AvgWriteSpeed", "Průměrný zápis: {0} MB/s") ?? "Průměrný zápis: {0} MB/s", FormatSpeedForPdf(cert.AvgWriteSpeed, notAvailableText)), 520, y + 16, valueFont, textPaint);
            DrawText(canvas, string.Format(_locale?.GetString("CertificatePdf.AvgReadSpeed", "Průměrné čtení: {0} MB/s") ?? "Průměrné čtení: {0} MB/s", FormatSpeedForPdf(cert.AvgReadSpeed, notAvailableText)), 520, y + 46, valueFont, textPaint);
            DrawText(canvas, string.Format(_locale?.GetString("CertificatePdf.HealthStatus", "Stav: {0}") ?? "Stav: {0}", cert.HealthStatus), 520, y + 76, valueFont, textPaint);

            if (isSanitizationTest)
            {
                var verificationText = cert.DataVerified
                    ? _locale?.GetString("CertificatePdf.Yes", "Ano") ?? "Ano"
                    : _locale?.GetString("CertificatePdf.No", "Ne") ?? "Ne";

                DrawText(canvas, string.Format(_locale?.GetString("CertificatePdf.SanitizationMethod", "Metoda sanitizace: {0}") ?? "Metoda sanitizace: {0}", string.IsNullOrWhiteSpace(cert.SanitizationMethod) ? notAvailableText : cert.SanitizationMethod), 64, y + 136, valueFont, textPaint);
                DrawText(canvas, string.Format(_locale?.GetString("CertificatePdf.DataVerified", "Verifikace dat: {0}") ?? "Verifikace dat: {0}", verificationText), 64, y + 166, valueFont, textPaint);
                DrawText(canvas, string.Format(_locale?.GetString("CertificatePdf.PartitionScheme", "Schéma oddílů: {0}") ?? "Schéma oddílů: {0}", string.IsNullOrWhiteSpace(cert.PartitionScheme) ? notAvailableText : cert.PartitionScheme), 64, y + 196, valueFont, textPaint);
                DrawText(canvas, string.Format(_locale?.GetString("CertificatePdf.FileSystem", "Souborový systém: {0}") ?? "Souborový systém: {0}", string.IsNullOrWhiteSpace(cert.FileSystem) ? notAvailableText : cert.FileSystem), 520, y + 136, valueFont, textPaint);
                DrawText(canvas, string.Format(_locale?.GetString("CertificatePdf.VolumeLabel", "Název svazku: {0}") ?? "Název svazku: {0}", string.IsNullOrWhiteSpace(cert.VolumeLabel) ? notAvailableText : cert.VolumeLabel), 520, y + 166, valueFont, textPaint);
            }

            if (isSeekTest)
            {
                var seekY = isSanitizationTest ? y + 196 : y + 136;
                DrawText(canvas, string.Format(_locale?.GetString("CertificatePdf.SeekAvgLatency", "Průměrná seek latence: {0} ms") ?? "Průměrná seek latence: {0} ms", cert.SeekAvgLatencyMs.HasValue ? cert.SeekAvgLatencyMs.Value.ToString("F2", CultureInfo.InvariantCulture) : notAvailableText), 520, seekY, valueFont, textPaint);
                DrawText(canvas, string.Format(_locale?.GetString("CertificatePdf.SeekP95Latency", "P95 seek latence: {0} ms") ?? "P95 seek latence: {0} ms", cert.SeekP95LatencyMs.HasValue ? cert.SeekP95LatencyMs.Value.ToString("F2", CultureInfo.InvariantCulture) : notAvailableText), 520, seekY + 30, valueFont, textPaint);
                if (!isSanitizationTest && !string.IsNullOrWhiteSpace(cert.SeekTestSummary))
                    DrawTextWrapped(canvas, cert.SeekTestSummary, 64, y + 166, 430, 60, smallFont, textPaint);
            }

            cancellationToken.ThrowIfCancellationRequested();

            // SMART summary
            y += testResultsHeight + 20;
            DrawText(canvas, _locale?.GetString("CertificatePdf.SmartSummary", "SMART souhrn") ?? "SMART souhrn", 48, y, sectionFont, accentPaint);
            y += 34;
            canvas.DrawRect(48, y, CertWidth - 96, 190, panelPaint);
            canvas.DrawRect(48, y, CertWidth - 96, 190, borderPaint);
            DrawText(canvas, string.Format(_locale?.GetString("CertificatePdf.SmartPowerOnHours", "Provozní hodiny: {0}") ?? "Provozní hodiny: {0}", cert.PowerOnHours > 0 ? cert.PowerOnHours.ToString("#,0", CultureInfo.InvariantCulture) : _locale?.GetString("CertificatePdf.NA", "N/A") ?? "N/A"), 64, y + 16, valueFont, textPaint);
            DrawText(canvas, string.Format(_locale?.GetString("CertificatePdf.SmartPowerCycles", "Počet startů: {0}") ?? "Počet startů: {0}", cert.PowerCycles > 0 ? cert.PowerCycles.ToString("#,0", CultureInfo.InvariantCulture) : _locale?.GetString("CertificatePdf.NA", "N/A") ?? "N/A"), 64, y + 44, valueFont, textPaint);
            DrawText(canvas, string.Format(_locale?.GetString("CertificatePdf.SmartReallocatedSectors", "Realokované sektory: {0}") ?? "Realokované sektory: {0}", cert.ReallocatedSectors), 520, y + 16, valueFont, textPaint);
            DrawText(canvas, string.Format(_locale?.GetString("CertificatePdf.SmartPendingSectors", "Čekající sektory: {0}") ?? "Čekající sektory: {0}", cert.PendingSectors), 520, y + 44, valueFont, textPaint);
            DrawText(canvas, _locale?.GetString("CertificatePdf.GradeLegend", "Legenda známek:") ?? "Legenda známek:", 64, y + 82, valueFont, accentPaint);
            DrawText(canvas, _locale?.GetString("CertificatePdf.GradeAB", "A = výborný stav | B = velmi dobrý stav") ?? "A = výborný stav | B = velmi dobrý stav", 64, y + 110, smallFont, textPaint);
            DrawText(canvas, _locale?.GetString("CertificatePdf.GradeCD", "C = dobrý stav | D = opotřebený disk") ?? "C = dobrý stav | D = opotřebený disk", 64, y + 132, smallFont, textPaint);
            DrawText(canvas, _locale?.GetString("CertificatePdf.GradeEF", "E = rizikový disk | F = kritický / vadný") ?? "E = rizikový disk | F = kritický / vadný", 64, y + 154, smallFont, textPaint);

            cancellationToken.ThrowIfCancellationRequested();

            // Performance chart(s)
            y += 220;
            var isSeekChart = cert.SeekLatencyPoints.Count > 0;
            var (writePoints, readPoints) = GetProfilePointsForChart(cert);
            var hasSpeedData = writePoints.Count > 0 || readPoints.Count > 0;
            var hasBothCharts = isSeekChart && hasSpeedData;

            float chartX = 72f;
            float chartW = CertWidth - 160f;

            if (hasBothCharts)
            {
                // Dual-chart layout for AbsoluteDestructive tests:
                // Top: Sanitization speed profile (all 4 series: pass1 write/read, pass2 write/read)
                // Bottom: Seek latency scatter chart (full stroke only)
                float topChartH = 200f;
                float bottomChartH = 200f;
                float gapBetweenCharts = 30f;

                // Check if we have 4 sanitization series (Absolute Destructive Test)
                var hasFourSeries = HasFourSanitizationSeries(cert);

                // --- Top chart: Sanitization speed profile ---
                // Colors for 4 series: pass1 write = red, pass1 read = green, pass2 write = dark red, pass2 read = dark green
                using var pass1WritePen = new SKPaint { Color = new SKColor(220, 38, 38), IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 2.5f, StrokeCap = SKStrokeCap.Round };
                using var pass1ReadPen = new SKPaint { Color = new SKColor(5, 150, 105), IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 2.5f, StrokeCap = SKStrokeCap.Round };
                using var pass2WritePen = new SKPaint { Color = new SKColor(185, 28, 28), IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 2.5f, StrokeCap = SKStrokeCap.Round, PathEffect = SKPathEffect.CreateDash(new float[] { 6, 3 }, 0) };
                using var pass2ReadPen = new SKPaint { Color = new SKColor(21, 128, 61), IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 2.5f, StrokeCap = SKStrokeCap.Round, PathEffect = SKPathEffect.CreateDash(new float[] { 6, 3 }, 0) };

                var topTitle = _locale?.GetString("CertificatePdf.SanitizationProfile", "Profil sanitizace (4 průběhy)") ?? "Profil sanitizace (4 průběhy)";
                DrawText(canvas, topTitle, 48, y, sectionFont, accentPaint);
                y += 34;
                float topChartY = y;
                canvas.DrawRect(chartX, topChartY, chartW, topChartH, borderPaint);

                // Calculate max speed across all 4 series
                var allSpeeds = new List<double>();
                if (hasFourSeries)
                {
                    allSpeeds.AddRange(cert.Sanitize1WritePoints?.Where(v => v > 0) ?? Array.Empty<double>());
                    allSpeeds.AddRange(cert.Sanitize1ReadPoints?.Where(v => v > 0) ?? Array.Empty<double>());
                    allSpeeds.AddRange(cert.Sanitize2WritePoints?.Where(v => v > 0) ?? Array.Empty<double>());
                    allSpeeds.AddRange(cert.Sanitize2ReadPoints?.Where(v => v > 0) ?? Array.Empty<double>());
                }
                else
                {
                    allSpeeds.AddRange(writePoints);
                    allSpeeds.AddRange(readPoints);
                }
                var maxSpeed = allSpeeds.Count > 0 ? allSpeeds.Max() : 1;
                if (maxSpeed <= 0) maxSpeed = 1;

                canvas.DrawLine(chartX + 30, topChartY + 14, chartX + 30, topChartY + topChartH - 26, axisPen);
                canvas.DrawLine(chartX + 30, topChartY + topChartH - 26, chartX + chartW - 20, topChartY + topChartH - 26, axisPen);
                for (int g = 1; g <= 3; g++)
                {
                    float gx = chartX + 30 + (chartW - 50) * g / 4f;
                    canvas.DrawLine(gx, topChartY + 14, gx, topChartY + topChartH - 26, axisPen);
                }

                if (hasFourSeries)
                {
                    // Draw all 4 series
                    DrawProfilePolyline(canvas, pass1WritePen,
                        cert.Sanitize1WritePoints?.ToList() ?? new List<double>(),
                        maxSpeed, chartX + 30, topChartY + 14, chartW - 50, topChartH - 40);
                    DrawProfilePolyline(canvas, pass1ReadPen,
                        cert.Sanitize1ReadPoints?.ToList() ?? new List<double>(),
                        maxSpeed, chartX + 30, topChartY + 14, chartW - 50, topChartH - 40);
                    DrawProfilePolyline(canvas, pass2WritePen,
                        cert.Sanitize2WritePoints?.ToList() ?? new List<double>(),
                        maxSpeed, chartX + 30, topChartY + 14, chartW - 50, topChartH - 40);
                    DrawProfilePolyline(canvas, pass2ReadPen,
                        cert.Sanitize2ReadPoints?.ToList() ?? new List<double>(),
                        maxSpeed, chartX + 30, topChartY + 14, chartW - 50, topChartH - 40);
                }
                else
                {
                    // Fallback: draw single pass write/read
                    DrawProfilePolyline(canvas, pass1WritePen, writePoints, maxSpeed, chartX + 30, topChartY + 14, chartW - 50, topChartH - 40);
                    DrawProfilePolyline(canvas, pass1ReadPen, readPoints, maxSpeed, chartX + 30, topChartY + 14, chartW - 50, topChartH - 40);
                }

                DrawText(canvas, _locale?.GetString("CertificatePdf.Mbps", "MB/s") ?? "MB/s", chartX - 4, topChartY + 8, chartLabelFont, mutedPaint);
                DrawText(canvas, $"{maxSpeed:F0}", chartX - 22, topChartY + 14, chartLabelFont, mutedPaint);
                DrawText(canvas, $"{maxSpeed / 2:F0}", chartX - 22, topChartY + (topChartH - 40) / 2 + 10, chartLabelFont, mutedPaint);
                DrawText(canvas, "0", chartX - 12, topChartY + topChartH - 30, chartLabelFont, mutedPaint);
                DrawText(canvas, _locale?.GetString("CertificatePdf.Percent0", "0 %") ?? "0 %", chartX + 26, topChartY + topChartH - 18, chartLabelFont, mutedPaint);
                DrawText(canvas, _locale?.GetString("CertificatePdf.Percent50", "50 %") ?? "50 %", chartX + chartW / 2 - 8, topChartY + topChartH - 18, chartLabelFont, mutedPaint);
                DrawText(canvas, _locale?.GetString("CertificatePdf.Percent100", "100 %") ?? "100 %", chartX + chartW - 40, topChartY + topChartH - 18, chartLabelFont, mutedPaint);

                // Legend with 4 colors
                using var legendP1Write = new SKPaint { Color = new SKColor(220, 38, 38), IsAntialias = true };
                using var legendP1Read = new SKPaint { Color = new SKColor(5, 150, 105), IsAntialias = true };
                using var legendP2Write = new SKPaint { Color = new SKColor(185, 28, 28), IsAntialias = true };
                using var legendP2Read = new SKPaint { Color = new SKColor(21, 128, 61), IsAntialias = true };

                if (hasFourSeries)
                {
                    DrawText(canvas, "1. Zápis", chartX + chartW - 240, topChartY + 8, chartLabelFont, legendP1Write);
                    DrawText(canvas, "1. Čtení", chartX + chartW - 160, topChartY + 8, chartLabelFont, legendP1Read);
                    DrawText(canvas, "2. Zápis", chartX + chartW - 240, topChartY + 24, chartLabelFont, legendP2Write);
                    DrawText(canvas, "2. Čtení", chartX + chartW - 160, topChartY + 24, chartLabelFont, legendP2Read);
                }
                else
                {
                    DrawText(canvas, _locale?.GetString("CertificatePdf.Write", "Zápis") ?? "Zápis", chartX + chartW - 150, topChartY + 8, chartLabelFont, legendP1Write);
                    DrawText(canvas, _locale?.GetString("CertificatePdf.Read", "Čtení") ?? "Čtení", chartX + chartW - 90, topChartY + 8, chartLabelFont, legendP1Read);
                }

                // --- Bottom chart: Seek latency scatter (full stroke only) ---
                y = topChartY + topChartH + gapBetweenCharts;
                var bottomTitle = _locale?.GetString("CertificatePdf.SeekLatencyChart", "Seek latence (Full Stroke)") ?? "Seek latence (Full Stroke)";
                DrawText(canvas, bottomTitle, 48, y, sectionFont, accentPaint);

                // Seek text summary next to title
                if (!string.IsNullOrWhiteSpace(cert.SeekTestSummary))
                {
                    DrawText(canvas, cert.SeekTestSummary, 400, y, smallFont, mutedPaint);
                }

                y += 34;
                float bottomChartY = y;
                canvas.DrawRect(chartX, bottomChartY, chartW, bottomChartH, borderPaint);

                var latencies = cert.SeekLatencyPoints.Where(v => v > 0).ToList();
                if (latencies.Count > 0)
                {
                    var maxLatency = latencies.Max();
                    var yMax = Math.Max(maxLatency * 1.15, maxLatency + 1);
                    canvas.DrawLine(chartX + 30, bottomChartY + 14, chartX + 30, bottomChartY + bottomChartH - 26, axisPen);
                    canvas.DrawLine(chartX + 30, bottomChartY + bottomChartH - 26, chartX + chartW - 20, bottomChartY + bottomChartH - 26, axisPen);
                    for (int g = 1; g <= 3; g++)
                    {
                        float gy = bottomChartY + 14 + (bottomChartH - 40) * g / 4f;
                        canvas.DrawLine(chartX + 30, gy, chartX + chartW - 20, gy, axisPen);
                    }
                    using var dotPaint = new SKPaint { Color = new SKColor(30, 64, 175), Style = SKPaintStyle.Fill, IsAntialias = true };
                    float plotW = chartW - 50;
                    float plotH = bottomChartH - 40;
                    for (var i = 0; i < latencies.Count; i++)
                    {
                        float sx = chartX + 30 + (i / (float)Math.Max(1, latencies.Count - 1)) * plotW;
                        float sy = bottomChartY + 14 + plotH - (float)(latencies[i] / yMax * plotH);
                        canvas.DrawCircle(sx, sy, 2.4f, dotPaint);
                    }
                    DrawText(canvas, _locale?.GetString("CertificatePdf.Ms", "ms") ?? "ms", chartX - 4, bottomChartY + 8, chartLabelFont, mutedPaint);
                    DrawText(canvas, $"{yMax:F1}", chartX - 22, bottomChartY + 14, chartLabelFont, mutedPaint);
                    DrawText(canvas, $"{yMax / 2:F1}", chartX - 22, bottomChartY + (bottomChartH - 40) / 2 + 10, chartLabelFont, mutedPaint);
                    DrawText(canvas, "0", chartX - 12, bottomChartY + bottomChartH - 30, chartLabelFont, mutedPaint);
                    DrawText(canvas, "1", chartX + 26, bottomChartY + bottomChartH - 18, chartLabelFont, mutedPaint);
                    var midLabel = Math.Max(1, latencies.Count / 2).ToString(CultureInfo.InvariantCulture);
                    DrawText(canvas, midLabel, chartX + 30 + plotW / 2f - 8, bottomChartY + bottomChartH - 18, chartLabelFont, mutedPaint);
                    DrawText(canvas, latencies.Count.ToString(CultureInfo.InvariantCulture), chartX + chartW - 40, bottomChartY + bottomChartH - 18, chartLabelFont, mutedPaint);
                    using var legendDotPaint = new SKPaint { Color = new SKColor(30, 64, 175), IsAntialias = true };
                    DrawText(canvas, _locale?.GetString("CertificatePdf.Latency", "Latence") ?? "Latence", chartX + chartW - 120, bottomChartY + 8, chartLabelFont, legendDotPaint);

                    // Draw P95 and P99 threshold lines on seek chart
                    if (cert.SeekP95LatencyMs > 0)
                    {
                        using var p95Pen = new SKPaint { Color = new SKColor(245, 158, 11), IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1.5f, PathEffect = SKPathEffect.CreateDash(new float[] { 4, 3 }, 0) };
                        var p95Y = bottomChartY + 14 + plotH - (float)(cert.SeekP95LatencyMs.Value / yMax * plotH);
                        if (p95Y >= bottomChartY + 14 && p95Y <= bottomChartY + bottomChartH - 26)
                            canvas.DrawLine(chartX + 30, p95Y, chartX + chartW - 20, p95Y, p95Pen);
                        DrawText(canvas, $"P95={cert.SeekP95LatencyMs.Value:F1}", chartX + chartW - 90, bottomChartY + 24, chartLabelFont, p95Pen);
                    }
                    if (cert.SeekP99LatencyMs > 0)
                    {
                        using var p99Pen = new SKPaint { Color = new SKColor(220, 38, 38), IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1.5f, PathEffect = SKPathEffect.CreateDash(new float[] { 2, 2 }, 0) };
                        var p99Y = bottomChartY + 14 + plotH - (float)(cert.SeekP99LatencyMs.Value / yMax * plotH);
                        if (p99Y >= bottomChartY + 14 && p99Y <= bottomChartY + bottomChartH - 26)
                            canvas.DrawLine(chartX + 30, p99Y, chartX + chartW - 20, p99Y, p99Pen);
                        DrawText(canvas, $"P99={cert.SeekP99LatencyMs.Value:F1}", chartX + chartW - 90, bottomChartY + 10, chartLabelFont, p99Pen);
                    }
                }
                else
                {
                    var noDataText = _locale?.GetString("CertificatePdf.NoChartData", "Data nejsou k dispozici") ?? "Data nejsou k dispozici";
                    using var noDataFont = ResolveFont(18, bold: false);
                    float textWidth = noDataFont.MeasureText(noDataText);
                    float textX = chartX + (chartW - textWidth) / 2f;
                    float textY = bottomChartY + bottomChartH / 2f - noDataFont.Size / 2f;
                    DrawText(canvas, noDataText, textX, textY, noDataFont, mutedPaint);
                }

                y = bottomChartY + bottomChartH;

                // ── Sanitization comparison table ──
                if (cert.Sanitize1AvgWriteMBps > 0 || cert.Sanitize2AvgWriteMBps > 0)
                {
                    y += 10;
                    var tableTitle = _locale?.GetString("CertificatePdf.SanitizationComparison", "Porovnání sanitizací") ?? "Porovnání sanitizací";
                    DrawText(canvas, tableTitle, 48, y, sectionFont, accentPaint);
                    y += 34;

                    float tableY = y;
                    float tableW = CertWidth - 96;
                    float tableH = 90;
                    canvas.DrawRect(48, tableY, tableW, tableH, panelPaint);
                    canvas.DrawRect(48, tableY, tableW, tableH, borderPaint);

                    // Headers
                    float col1X = 64, col2X = 300, col3X = 500, col4X = 700;
                    DrawText(canvas, _locale?.GetString("CertificatePdf.Metric", "Metrika") ?? "Metrika", col1X, tableY + 8, labelFont, textPaint);
                    DrawText(canvas, _locale?.GetString("CertificatePdf.Sanitization1", "Sanitizace 1") ?? "Sanitizace 1", col2X, tableY + 8, labelFont, textPaint);
                    DrawText(canvas, _locale?.GetString("CertificatePdf.Sanitization2", "Sanitizace 2") ?? "Sanitizace 2", col3X, tableY + 8, labelFont, textPaint);
                    DrawText(canvas, _locale?.GetString("CertificatePdf.Change", "Změna") ?? "Změna", col4X, tableY + 8, labelFont, textPaint);

                    // Write speed row
                    var s1Write = cert.Sanitize1AvgWriteMBps ?? 0;
                    var s2Write = cert.Sanitize2AvgWriteMBps ?? 0;
                    var writeDelta = cert.WriteSpeedChangePercent ?? (s1Write > 0 ? ((s2Write - s1Write) / s1Write) * 100 : 0);
                    DrawText(canvas, _locale?.GetString("CertificatePdf.WriteSpeed", "Zápis (MB/s)") ?? "Zápis (MB/s)", col1X, tableY + 44, valueFont, textPaint);
                    DrawText(canvas, s1Write > 0 ? s1Write.ToString("F1", CultureInfo.InvariantCulture) : "—", col2X, tableY + 44, valueFont, textPaint);
                    DrawText(canvas, s2Write > 0 ? s2Write.ToString("F1", CultureInfo.InvariantCulture) : "—", col3X, tableY + 44, valueFont, textPaint);
                    DrawText(canvas, writeDelta != 0 ? $"{writeDelta:+0.0;-0.0}%" : "—", col4X, tableY + 44, valueFont, textPaint);

                    // Read speed row
                    var s1Read = cert.Sanitize1AvgReadMBps ?? 0;
                    var s2Read = cert.Sanitize2AvgReadMBps ?? 0;
                    var readDelta = cert.ReadSpeedChangePercent ?? (s1Read > 0 ? ((s2Read - s1Read) / s1Read) * 100 : 0);
                    DrawText(canvas, _locale?.GetString("CertificatePdf.ReadSpeed", "Čtení (MB/s)") ?? "Čtení (MB/s)", col1X, tableY + 72, valueFont, textPaint);
                    DrawText(canvas, s1Read > 0 ? s1Read.ToString("F1", CultureInfo.InvariantCulture) : "—", col2X, tableY + 72, valueFont, textPaint);
                    DrawText(canvas, s2Read > 0 ? s2Read.ToString("F1", CultureInfo.InvariantCulture) : "—", col3X, tableY + 72, valueFont, textPaint);
                    DrawText(canvas, readDelta != 0 ? $"{readDelta:+0.0;-0.0}%" : "—", col4X, tableY + 72, valueFont, textPaint);

                    y = (int)(tableY + tableH);
                }

                // ── Seek statistics table ──
                if (cert.SeekAvgLatencyMs > 0)
                {
                    y += 10;
                    var seekTableTitle = _locale?.GetString("CertificatePdf.SeekStatistics", "Seek statistika") ?? "Seek statistika";
                    DrawText(canvas, seekTableTitle, 48, y, sectionFont, accentPaint);
                    y += 34;

                    float seekTableY = y;
                    float seekTableW = CertWidth - 96;
                    float seekTableH = 60;
                    canvas.DrawRect(48, seekTableY, seekTableW, seekTableH, panelPaint);
                    canvas.DrawRect(48, seekTableY, seekTableW, seekTableH, borderPaint);

                    float seekCol1 = 64, seekCol2 = 240, seekCol3 = 420, seekCol4 = 580, seekCol5 = 740;
                    DrawText(canvas, _locale?.GetString("CertificatePdf.Average", "Průměr") ?? "Průměr", seekCol1, seekTableY + 8, labelFont, textPaint);
                    DrawText(canvas, _locale?.GetString("CertificatePdf.Minimum", "Minimum") ?? "Minimum", seekCol2, seekTableY + 8, labelFont, textPaint);
                    DrawText(canvas, _locale?.GetString("CertificatePdf.Maximum", "Maximum") ?? "Maximum", seekCol3, seekTableY + 8, labelFont, textPaint);
                    DrawText(canvas, "P95", seekCol4, seekTableY + 8, labelFont, textPaint);
                    DrawText(canvas, "P99", seekCol5, seekTableY + 8, labelFont, textPaint);

                    DrawText(canvas, $"{cert.SeekAvgLatencyMs:F2} ms", seekCol1, seekTableY + 42, valueFont, textPaint);
                    DrawText(canvas, $"{cert.SeekMinLatencyMs:F2} ms", seekCol2, seekTableY + 42, valueFont, textPaint);
                    DrawText(canvas, $"{cert.SeekMaxLatencyMs:F2} ms", seekCol3, seekTableY + 42, valueFont, textPaint);
                    DrawText(canvas, $"{cert.SeekP95LatencyMs:F2} ms", seekCol4, seekTableY + 42, valueFont, textPaint);
                    DrawText(canvas, $"{cert.SeekP99LatencyMs:F2} ms", seekCol5, seekTableY + 42, valueFont, textPaint);

                    y = (int)(seekTableY + seekTableH);
                }
            }
            else
            {
                // Single-chart layout (original behavior)
                var chartTitle = isSeekChart
                    ? (_locale?.GetString("CertificatePdf.SeekLatencyChart", "Seek latence") ?? "Seek latence")
                    : (_locale?.GetString("CertificatePdf.PerformanceProfile", "Výkonový profil testu") ?? "Výkonový profil testu");
                DrawText(canvas, chartTitle, 48, y, sectionFont, accentPaint);
                y += 34;

                float chartY = y;
                float chartH = 260f;
                canvas.DrawRect(chartX, chartY, chartW, chartH, borderPaint);

                if (!string.IsNullOrWhiteSpace(cert.ChartImagePath) && File.Exists(cert.ChartImagePath))
                {
                    using var chartImage = SKBitmap.Decode(cert.ChartImagePath);
                    if (chartImage != null)
                        canvas.DrawBitmap(chartImage, new SKRect(chartX, chartY, chartX + chartW, chartY + chartH));
                }
                else if (isSeekChart)
                {
                    var latencies = cert.SeekLatencyPoints.Where(v => v > 0).ToList();
                    if (latencies.Count > 0)
                    {
                        var maxLatency = latencies.Max();
                        var yMax = Math.Max(maxLatency * 1.15, maxLatency + 1);
                        canvas.DrawLine(chartX + 30, chartY + 14, chartX + 30, chartY + chartH - 26, axisPen);
                        canvas.DrawLine(chartX + 30, chartY + chartH - 26, chartX + chartW - 20, chartY + chartH - 26, axisPen);
                        for (int g = 1; g <= 3; g++)
                        {
                            float gy = chartY + 14 + (chartH - 40) * g / 4f;
                            canvas.DrawLine(chartX + 30, gy, chartX + chartW - 20, gy, axisPen);
                        }
                        using var dotPaint = new SKPaint { Color = new SKColor(220, 38, 38), Style = SKPaintStyle.Fill, IsAntialias = true };
                        float plotW = chartW - 50;
                        float plotH = chartH - 40;
                        for (var i = 0; i < latencies.Count; i++)
                        {
                            float sx = chartX + 30 + (i / (float)Math.Max(1, latencies.Count - 1)) * plotW;
                            float sy = chartY + 14 + plotH - (float)(latencies[i] / yMax * plotH);
                            canvas.DrawCircle(sx, sy, 2.4f, dotPaint);
                        }
                        DrawText(canvas, _locale?.GetString("CertificatePdf.Ms", "ms") ?? "ms", chartX - 4, chartY + 8, chartLabelFont, mutedPaint);
                        DrawText(canvas, $"{yMax:F1}", chartX - 22, chartY + 14, chartLabelFont, mutedPaint);
                        DrawText(canvas, $"{yMax / 2:F1}", chartX - 22, chartY + (chartH - 40) / 2 + 10, chartLabelFont, mutedPaint);
                        DrawText(canvas, "0", chartX - 12, chartY + chartH - 30, chartLabelFont, mutedPaint);
                        DrawText(canvas, "1", chartX + 26, chartY + chartH - 18, chartLabelFont, mutedPaint);
                        var midLabel = Math.Max(1, latencies.Count / 2).ToString(CultureInfo.InvariantCulture);
                        DrawText(canvas, midLabel, chartX + 30 + plotW / 2f - 8, chartY + chartH - 18, chartLabelFont, mutedPaint);
                        DrawText(canvas, latencies.Count.ToString(CultureInfo.InvariantCulture), chartX + chartW - 40, chartY + chartH - 18, chartLabelFont, mutedPaint);
                        using var legendDotPaint = new SKPaint { Color = new SKColor(220, 38, 38), IsAntialias = true };
                        DrawText(canvas, _locale?.GetString("CertificatePdf.Latency", "Latence") ?? "Latence", chartX + chartW - 120, chartY + 8, chartLabelFont, legendDotPaint);
                    }
                    else
                    {
                        var noDataText = _locale?.GetString("CertificatePdf.NoChartData", "Data nejsou k dispozici") ?? "Data nejsou k dispozici";
                        using var noDataFont = ResolveFont(18, bold: false);
                        float textWidth = noDataFont.MeasureText(noDataText);
                        float textX = chartX + (chartW - textWidth) / 2f;
                        float textY = chartY + chartH / 2f - noDataFont.Size / 2f;
                        DrawText(canvas, noDataText, textX, textY, noDataFont, mutedPaint);
                    }
                }
                else
                {
                    canvas.DrawLine(chartX + 30, chartY + 14, chartX + 30, chartY + chartH - 26, axisPen);
                    canvas.DrawLine(chartX + 30, chartY + chartH - 26, chartX + chartW - 20, chartY + chartH - 26, axisPen);
                    for (int g = 1; g <= 3; g++)
                    {
                        float gx = chartX + 30 + (chartW - 50) * g / 4f;
                        canvas.DrawLine(gx, chartY + 14, gx, chartY + chartH - 26, axisPen);
                    }
                    var maxSpeed = 1.0;
                    if (hasSpeedData)
                    {
                        maxSpeed = Math.Max(writePoints.Count > 0 ? writePoints.Max() : 0, readPoints.Count > 0 ? readPoints.Max() : 0);
                        if (maxSpeed <= 0) maxSpeed = 1;
                        DrawProfilePolyline(canvas, writePen, writePoints, maxSpeed, chartX + 30, chartY + 14, chartW - 50, chartH - 40);
                        DrawProfilePolyline(canvas, readPen, readPoints, maxSpeed, chartX + 30, chartY + 14, chartW - 50, chartH - 40);
                        if (cert.StallProfilePoints.Count > 0)
                        {
                            using var stallPaint = new SKPaint { Color = SKColors.Red, Style = SKPaintStyle.Fill, IsAntialias = true };
                            var stallCount = cert.StallProfilePoints.Count;
                            for (var si = 0; si < stallCount; si++)
                            {
                                if (cert.StallProfilePoints[si])
                                {
                                    float sx = chartX + 30 + (chartW - 50) * si / (float)Math.Max(1, stallCount - 1);
                                    float sy = chartY + chartH - 26;
                                    canvas.DrawCircle(sx, sy, 4f, stallPaint);
                                }
                            }
                            using var legendStallPaint = new SKPaint { Color = SKColors.Red, IsAntialias = true };
                            DrawText(canvas, _locale?.GetString("CertificatePdf.Stall", "ZamrznutĂ­") ?? "ZamrznutĂ­", chartX + chartW - 150, chartY + 24, chartLabelFont, legendStallPaint);
                        }
                    }
                    else
                    {
                        var noDataText = _locale?.GetString("CertificatePdf.NoChartData", "Data nejsou k dispozici") ?? "Data nejsou k dispozici";
                        using var noDataFont = ResolveFont(18, bold: false);
                        float textWidth = noDataFont.MeasureText(noDataText);
                        float textX = chartX + (chartW - textWidth) / 2f;
                        float textY = chartY + chartH / 2f - noDataFont.Size / 2f;
                        DrawText(canvas, noDataText, textX, textY, noDataFont, mutedPaint);
                    }
                    DrawText(canvas, _locale?.GetString("CertificatePdf.Mbps", "MB/s") ?? "MB/s", chartX - 4, chartY + 8, chartLabelFont, mutedPaint);
                    DrawText(canvas, $"{maxSpeed:F0}", chartX - 22, chartY + 14, chartLabelFont, mutedPaint);
                    DrawText(canvas, $"{maxSpeed / 2:F0}", chartX - 22, chartY + (chartH - 40) / 2 + 10, chartLabelFont, mutedPaint);
                    DrawText(canvas, "0", chartX - 12, chartY + chartH - 30, chartLabelFont, mutedPaint);
                    DrawText(canvas, _locale?.GetString("CertificatePdf.Percent0", "0 %") ?? "0 %", chartX + 26, chartY + chartH - 18, chartLabelFont, mutedPaint);
                    DrawText(canvas, _locale?.GetString("CertificatePdf.Percent25", "25 %") ?? "25 %", chartX + (chartW * 0.25f) - 8, chartY + chartH - 18, chartLabelFont, mutedPaint);
                    DrawText(canvas, _locale?.GetString("CertificatePdf.Percent50", "50 %") ?? "50 %", chartX + chartW / 2 - 8, chartY + chartH - 18, chartLabelFont, mutedPaint);
                    DrawText(canvas, _locale?.GetString("CertificatePdf.Percent75", "75 %") ?? "75 %", chartX + (chartW * 0.75f) - 8, chartY + chartH - 18, chartLabelFont, mutedPaint);
                    DrawText(canvas, _locale?.GetString("CertificatePdf.Percent100", "100 %") ?? "100 %", chartX + chartW - 40, chartY + chartH - 18, chartLabelFont, mutedPaint);
                    using var legendWritePaint = new SKPaint { Color = new SKColor(220, 38, 38), IsAntialias = true };
                    using var legendReadPaint = new SKPaint { Color = new SKColor(5, 150, 105), IsAntialias = true };
                    DrawText(canvas, _locale?.GetString("CertificatePdf.Write", "ZĂˇpis") ?? "ZĂˇpis", chartX + chartW - 150, chartY + 8, chartLabelFont, legendWritePaint);
                    DrawText(canvas, _locale?.GetString("CertificatePdf.Read", "ÄŚtenĂ­") ?? "ÄŚtenĂ­", chartX + chartW - 90, chartY + 8, chartLabelFont, legendReadPaint);
                }

                y = chartY + chartH;
            }

            cancellationToken.ThrowIfCancellationRequested();

            // Recommendation - spacing depends on content density
            // If we already showed comparison tables (hasBothCharts), less spacing is needed
            if (hasBothCharts)
                y += 30;
            else
                y += 290;
            DrawText(canvas, _locale?.GetString("CertificatePdf.Recommendations", "Doporučení") ?? "Doporučení", 48, y, sectionFont, accentPaint);
            y += 34;
            canvas.DrawRect(48, y, CertWidth - 96, 140, panelPaint);
            canvas.DrawRect(48, y, CertWidth - 96, 140, borderPaint);
            DrawTextWrapped(canvas, cert.RecommendationNotes ?? _locale?.GetString("CertificatePdf.NotAvailable", "Není k dispozici") ?? "Není k dispozici", 64, y + 16, CertWidth - 130, 100, valueFont, textPaint);

            cancellationToken.ThrowIfCancellationRequested();

            // Diagnostic notes
            if (!string.IsNullOrWhiteSpace(cert.Notes))
            {
                y += 160;
                DrawText(canvas, _locale?.GetString("CertificatePdf.Reasons", "Důvody hodnocení") ?? "Důvody hodnocení", 48, y, sectionFont, accentPaint);
                y += 34;
                float notesHeight = Math.Max(60, valueFont.MeasureText(cert.Notes) / (CertWidth - 130) * valueFont.Size * 1.5f + 20);
                canvas.DrawRect(48, y, CertWidth - 96, notesHeight, panelPaint);
                canvas.DrawRect(48, y, CertWidth - 96, notesHeight, borderPaint);
                DrawTextWrapped(canvas, cert.Notes, 64, y + 16, CertWidth - 130, notesHeight - 20, valueFont, textPaint);
            }

            cancellationToken.ThrowIfCancellationRequested();

            // Encode as JPEG
            using var image = surface.Snapshot();
            using var data = image.Encode(SKEncodedImageFormat.Jpeg, 92);
            return data.ToArray();
        });
    }

    /// <summary>
    /// Second A4 page for an optional manual interpretation. The first page
    /// retains the original algorithmically calculated grade and conclusions.
    /// </summary>
    private Task<byte[]> RenderTechnicianAssessmentJpegAsync(DiskCertificate cert)
    {
        return Task.Run(() =>
        {
            using var surface = SKSurface.Create(new SKImageInfo(CertWidth, CertHeight));
            var canvas = surface.Canvas;
            canvas.Clear(SKColors.White);
            using var titleFont = ResolveFont(32, bold: true);
            using var valueFont = ResolveFont(19, bold: false);
            using var labelFont = ResolveFont(18, bold: true);
            using var titlePaint = new SKPaint { Color = new SKColor(15, 76, 129), IsAntialias = true };
            using var textPaint = new SKPaint { Color = SKColors.Black, IsAntialias = true };
            using var border = new SKPaint { Color = new SKColor(210, 215, 223), Style = SKPaintStyle.Stroke, StrokeWidth = 2f };
            canvas.DrawRect(24, 24, CertWidth - 48, CertHeight - 48, border);

            DrawText(canvas, _locale?.GetString("CertificatePdf.TechnicianAssessment", "Komentář technika (ručně doplněno)")
                ?? "Komentář technika (ručně doplněno)", 60, 64, titleFont, titlePaint);
            DrawText(canvas, $"{cert.DiskModel} / {cert.SerialNumber}", 60, 122, valueFont, textPaint);
            DrawText(canvas, $"{cert.CertificateNumber} · {cert.GeneratedAt:dd.MM.yyyy}", 60, 162, valueFont, textPaint);
            DrawText(canvas, $"Automatická známka: {cert.Grade} ({cert.Score:F0}/100)", 60, 215, labelFont, textPaint);
            DrawText(canvas, "Tato ruční poznámka nemění původní SMART a automatické hodnocení.", 60, 260, valueFont, textPaint);

            canvas.DrawRect(56, 310, CertWidth - 112, 1800, border);
            DrawTextWrapped(canvas, cert.TechnicianAssessment ?? "", 76, 336,
                CertWidth - 160, 1720, valueFont, textPaint);

            if(cert.TechnicianAssessmentUpdatedAtUtc.HasValue)
                DrawText(canvas, $"Upraveno: {cert.TechnicianAssessmentUpdatedAtUtc.Value.ToLocalTime():dd.MM.yyyy HH:mm}",
                    60, 2200, valueFont, textPaint);
            using var image = surface.Snapshot();
            using var data = image.Encode(SKEncodedImageFormat.Jpeg, 92);
            return data.ToArray();
        });
    }

    /// <summary>
    /// Resolves a font with cross-platform fallback chain.
    /// First tries embedded DejaVu Sans (works everywhere), then system fonts.
    /// </summary>
    private static SKFont ResolveFont(float size, bool bold)
    {
        var weight = bold ? SKFontStyleWeight.Bold : SKFontStyleWeight.Normal;

        // 1. Try embedded DejaVu Sans font (works on all platforms)
        var embeddedTypeface = LoadEmbeddedTypeface(bold);
        if (embeddedTypeface != null)
        {
            return new SKFont(embeddedTypeface, size);
        }

        // 2. Try system fonts as fallback
        string[] families = { FontSansSerif, FontSansSerifFallback, FontSansSerifSystem, "Helvetica", "sans-serif" };

        foreach (var family in families)
        {
            var typeface = SKTypeface.FromFamilyName(family, weight, SKFontStyleWidth.Normal, SKFontStyleSlant.Upright);
            if (typeface != null && typeface.FamilyName.Equals(family, StringComparison.OrdinalIgnoreCase))
            {
                return new SKFont(typeface, size);
            }
            typeface?.Dispose();
        }

        // 3. Ultimate fallback: system default
        return new SKFont(SKTypeface.Default, size);
    }

    /// <summary>
    /// Loads the embedded DejaVu Sans TTF font from assembly resources.
    /// Returns null if the embedded font is not available.
    /// </summary>
    private static SKTypeface? LoadEmbeddedTypeface(bool bold)
    {
        try
        {
            var resourceName = bold ? "DiskChecker.Infrastructure.Resources.DejaVuSans-Bold.ttf"
                                     : "DiskChecker.Infrastructure.Resources.DejaVuSans.ttf";
            var assembly = typeof(CertificateGenerator).Assembly;
            using var stream = assembly.GetManifestResourceStream(resourceName);
            if (stream != null)
            {
                // Copy to byte array so SkiaSharp can own the data
                using var ms = new MemoryStream();
                stream.CopyTo(ms);
                var fontBytes = ms.ToArray();
                return SKTypeface.FromStream(new MemoryStream(fontBytes));
            }
        }
        catch
        {
            // Ignore — fall back to system fonts
        }
        return null;
    }

    private static string SanitizePdfText(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return string.Empty;

        var sanitized = text
            .Replace("✅", "[OK]")
            .Replace("❌", "[X]")
            .Replace("⚠️", "[!]")
            .Replace("⚠", "[!]")
            .Replace("🌡", "Teplota")
            .Replace("⏱", "Cas")
            .Replace("🔋", "Wear")
            .Replace("🔧", "")
            .Replace("→", "->")
            .Replace("⇒", "=>")
            .Replace("–", "-")
            .Replace("—", "-")
            .Replace("−", "-")
            .Replace("•", "-")
            .Replace("Δ", "delta")
            .Replace("：", ":")
            .Replace("️", string.Empty);

        // Drop unsupported non-BMP symbols (mostly emoji). Keep Czech/Latin text.
        return string.Concat(sanitized.EnumerateRunes()
            .Where(r => r.Value <= 0xFFFF)
            .Select(r => r.ToString()));
    }

    private static void DrawText(SKCanvas canvas, string text, float x, float y, SKFont font, SKPaint paint)
    {
        canvas.DrawText(SanitizePdfText(text), x, y + font.Size, font, paint);
    }

    private static void DrawTextWrapped(SKCanvas canvas, string text, float x, float y, float maxWidth, float maxHeight, SKFont font, SKPaint paint)
    {
        // Simple word-wrap using SkiaSharp text measurement.  Emoji and several
        // symbol glyphs are intentionally normalized first because our embedded
        // DejaVu font does not contain them; Skia would render empty squares in
        // certificate notes/reasons.
        text = SanitizePdfText(text);
        var words = text.Split(' ');
        var lines = new List<string>();
        var currentLine = "";
        float lineHeight = font.Size * 1.4f;

        foreach (var word in words)
        {
            var testLine = string.IsNullOrEmpty(currentLine) ? word : currentLine + " " + word;
            if (font.MeasureText(testLine) > maxWidth && !string.IsNullOrEmpty(currentLine))
            {
                lines.Add(currentLine);
                currentLine = word;
            }
            else
            {
                currentLine = testLine;
            }
        }
        if (!string.IsNullOrEmpty(currentLine))
            lines.Add(currentLine);

        float cy = y;
        foreach (var line in lines)
        {
            if (cy + lineHeight > y + maxHeight) break;
            DrawText(canvas, line, x, cy, font, paint);
            cy += lineHeight;
        }
    }

    // ──────────────────────────────────────────────
    //  PDF document builder (lightweight, no deps)
    // ──────────────────────────────────────────────

    private static byte[] BuildImagePdfDocument(byte[] jpegBytes, int imageWidth, int imageHeight)
    {
        using var ms = new MemoryStream(jpegBytes.Length + 2048);
        using var writer = new StreamWriter(ms, System.Text.Encoding.ASCII, leaveOpen: true);
        var offsets = new List<long> { 0 };

        void WriteObject(int objectNumber, ReadOnlySpan<char> body)
        {
            writer.Flush();
            offsets.Add(ms.Position);
            writer.Write($"{objectNumber} 0 obj\n");
            writer.Write(body);
            writer.Write("\nendobj\n");
        }

        writer.Write("%PDF-1.4\n");

        WriteObject(1, "<< /Type /Catalog /Pages 2 0 R >>");
        WriteObject(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
        WriteObject(3, $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /XObject << /Im1 5 0 R >> >> /Contents 4 0 R >>");

        var content = "q\n595 0 0 842 0 0 cm\n/Im1 Do\nQ\n"u8;
        writer.Flush();
        offsets.Add(ms.Position);
        writer.Write("4 0 obj\n");
        writer.Write($"<< /Length {content.Length} >>\nstream\n");
        writer.Flush();
        ms.Write(content);
        writer.Write("endstream\nendobj\n");

        writer.Flush();
        offsets.Add(ms.Position);
        writer.Write("5 0 obj\n");
        writer.Write($"<< /Type /XObject /Subtype /Image /Width {imageWidth} /Height {imageHeight} /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode /Length {jpegBytes.Length} >>\nstream\n");
        writer.Flush();
        ms.Write(jpegBytes, 0, jpegBytes.Length);
        writer.Write("\nendstream\nendobj\n");

        writer.Flush();
        var xrefStart = ms.Position;
        writer.Write($"xref\n0 {offsets.Count}\n");
        writer.Write("0000000000 65535 f \n");
        for (var i = 1; i < offsets.Count; i++)
            writer.Write($"{offsets[i]:D10} 00000 n \n");

        writer.Write("trailer\n");
        writer.Write($"<< /Size {offsets.Count} /Root 1 0 R >>\n");
        writer.Write("startxref\n");
        writer.Write($"{xrefStart}\n");
        writer.Write("%%EOF");
        writer.Flush();

        return ms.ToArray();
    }

    private static byte[] BuildTwoPageImagePdfDocument(byte[] firstJpeg, byte[] secondJpeg, int width, int height)
    {
        using var ms = new MemoryStream(firstJpeg.Length + secondJpeg.Length + 4096);
        using var writer = new StreamWriter(ms, System.Text.Encoding.ASCII, leaveOpen: true);
        var offsets = new List<long> { 0 };

        void TextObject(int id, string body)
        {
            writer.Flush();
            offsets.Add(ms.Position);
            writer.Write($"{id} 0 obj\n{body}\nendobj\n");
        }

        void ContentObject(int id, string imageName)
        {
            var content = System.Text.Encoding.ASCII.GetBytes($"q\n595 0 0 842 0 0 cm\n/{imageName} Do\nQ\n");
            writer.Flush();
            offsets.Add(ms.Position);
            writer.Write($"{id} 0 obj\n<< /Length {content.Length} >>\nstream\n");
            writer.Flush();
            ms.Write(content);
            writer.Write("endstream\nendobj\n");
        }

        void ImageObject(int id, byte[] jpeg)
        {
            writer.Flush();
            offsets.Add(ms.Position);
            writer.Write($"{id} 0 obj\n<< /Type /XObject /Subtype /Image /Width {width} /Height {height} /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode /Length {jpeg.Length} >>\nstream\n");
            writer.Flush();
            ms.Write(jpeg);
            writer.Write("\nendstream\nendobj\n");
        }

        writer.Write("%PDF-1.4\n");
        TextObject(1, "<< /Type /Catalog /Pages 2 0 R >>");
        TextObject(2, "<< /Type /Pages /Kids [3 0 R 6 0 R] /Count 2 >>");
        TextObject(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /XObject << /Im1 5 0 R >> >> /Contents 4 0 R >>");
        ContentObject(4, "Im1");
        ImageObject(5, firstJpeg);
        TextObject(6, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /XObject << /Im2 8 0 R >> >> /Contents 7 0 R >>");
        ContentObject(7, "Im2");
        ImageObject(8, secondJpeg);

        writer.Flush();
        var xrefStart = ms.Position;
        writer.Write($"xref\n0 {offsets.Count}\n");
        writer.Write("0000000000 65535 f \n");
        for(var i = 1; i < offsets.Count; i++)
            writer.Write($"{offsets[i]:D10} 00000 n \n");
        writer.Write($"trailer\n<< /Size {offsets.Count} /Root 1 0 R >>\nstartxref\n{xrefStart}\n%%EOF");
        writer.Flush();
        return ms.ToArray();
    }

}
