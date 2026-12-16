using DiskChecker.Core.Models;
using DiskChecker.Core.Interfaces;
using Microsoft.Extensions.Logging;
using System.Globalization;
using System.Net;
using System.Text;

namespace DiskChecker.Application.Services;

/// <summary>
/// Service for sending test completion notifications via email.
/// </summary>
public partial class TestCompletionNotificationService
{
    private readonly IEmailSender _emailSender;
    private readonly IEmailSettingsService _emailSettingsService;
    private readonly ILogger<TestCompletionNotificationService> _logger;
    private readonly ILocaleProvider _locale;
    private readonly ISettingsService? _completionSettings;
    private readonly ICertificateGenerator? _certificateGenerator;

    // LoggerMessage delegates for better performance
    [LoggerMessage(Level = LogLevel.Warning, Message = "Email address is empty, skipping notification")]
    private partial void LogEmptyEmail();

    [LoggerMessage(Level = LogLevel.Information, Message = "Test completion notification sent to {RecipientEmail}")]
    private partial void LogNotificationSent(string recipientEmail);

    [LoggerMessage(Level = LogLevel.Error, Message = "Failed to send test completion notification to {RecipientEmail}")]
    private partial void LogNotificationFailed(Exception ex, string recipientEmail);

    [LoggerMessage(Level = LogLevel.Information, Message = "Test completion notification with report sent to {RecipientEmail}")]
    private partial void LogNotificationWithReportSent(string recipientEmail);

    [LoggerMessage(Level = LogLevel.Error, Message = "Failed to send test completion notification with report to {RecipientEmail}")]
    private partial void LogNotificationWithReportFailed(Exception ex, string recipientEmail);

    public TestCompletionNotificationService(
        IEmailSender emailSender,
        IEmailSettingsService emailSettingsService,
        ILogger<TestCompletionNotificationService> logger,
        ILocaleProvider locale,
        ISettingsService? completionSettings = null,
        ICertificateGenerator? certificateGenerator = null)
    {
        _emailSender = emailSender;
        _emailSettingsService = emailSettingsService;
        _logger = logger;
        _locale = locale;
        _completionSettings = completionSettings;
        _certificateGenerator = certificateGenerator;
    }

    /// <summary>
    /// Sends a test completion notification email.
    /// </summary>
    public async Task SendTestCompletionNotificationAsync(
        SurfaceTestResult result,
        string recipientEmail,
        string? diskName = null,
        CancellationToken cancellationToken = default)
    {
        var resolvedRecipient = ResolveRecipient(recipientEmail);
        if (string.IsNullOrWhiteSpace(resolvedRecipient))
        {
            LogEmptyEmail();
            return;
        }

        try
        {
            var locale = ScopeLocale(await ResolveReportLanguageAsync().ConfigureAwait(false));
            var subject = string.Format(locale.GetString("Notification.DiskTest.Subject", "🔍 Test disku {0} - {1}"), diskName ?? locale.GetString("Notification.Label.Unknown", "Unknown"), GetResultStatus(result, locale));
            var body = BuildEmailBody(result, diskName, locale);

            var message = new EmailMessage
            {
                ToAddress = resolvedRecipient,
                Subject = subject,
                HtmlBody = body
            };

            await _emailSender.SendAsync(message, cancellationToken);

            LogNotificationSent(resolvedRecipient);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogNotificationFailed(ex, resolvedRecipient);
            throw;
        }
    }

    /// <summary>
    /// Sends a test completion notification with attachment.
    /// </summary>
    public async Task SendTestCompletionWithReportAsync(
        SurfaceTestResult result,
        string recipientEmail,
        byte[]? reportPdf,
        string? diskName = null,
        DiskCertificate? certificate = null,
        string? attachmentFileName = null,
        CancellationToken cancellationToken = default)
    {
        var emailSettings = await _emailSettingsService.GetAsync(cancellationToken);
        var resolvedRecipient = ResolveRecipient(recipientEmail);
        if (string.IsNullOrWhiteSpace(resolvedRecipient))
        {
            LogEmptyEmail();
            return;
        }

        try
        {
            var locale = ScopeLocale(await ResolveReportLanguageAsync().ConfigureAwait(false));
            var subject = string.Format(locale.GetString("Notification.DiskTest.SubjectWithReport", "📊 Test disku {0} - Zpráva - {1}"), diskName ?? locale.GetString("Notification.Label.Unknown", "Unknown"), GetResultStatus(result, locale));
            var body = certificate != null
                ? BuildCertificateEmailBody(certificate, result, locale)
                : BuildEmailBody(result, diskName, locale, includeReport: true);

            var message = new EmailMessage
            {
                ToAddress = resolvedRecipient,
                Subject = subject,
                HtmlBody = body
            };

            if (emailSettings.IncludeCertificateAttachment)
            {
                ValidatePdf(reportPdf);
                message.Attachments.Add(new EmailAttachment
                {
                    FileName = string.IsNullOrWhiteSpace(attachmentFileName)
                        ? $"DiskCertificate_{DateTime.UtcNow:yyyyMMdd_HHmmss}.pdf"
                        : attachmentFileName,
                    Content = reportPdf!,
                    ContentType = "application/pdf"
                });
            }

            await _emailSender.SendAsync(message, cancellationToken);

            LogNotificationWithReportSent(resolvedRecipient);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogNotificationWithReportFailed(ex, resolvedRecipient);
            throw;
        }
    }

    /// <summary>
    /// Emails a PDF certificate for a persisted completed test. Safe to use with
    /// seek, surface and destructive tests: never invents a surface-test sample.
    /// Returns false when no recipient was configured. SMTP errors propagate.
    /// </summary>
    public Task<bool> SendStoredCertificateIfConfiguredAsync(
        DiskCertificate certificate, CancellationToken cancellationToken = default)
        => SendStoredCertificateIfConfiguredAsync(certificate, existingPdfPath: null, cancellationToken);

    /// <summary>
    /// Sends the already exported PDF of a completed, persisted test without
    /// regenerating it. Sanitization exports its certificate before optional
    /// formatting, and that exact file must be the email attachment.
    /// Returns false when no recipient is configured. SMTP errors propagate.
    /// </summary>
    public async Task<bool> SendStoredCertificateIfConfiguredAsync(
        DiskCertificate certificate, string? existingPdfPath,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(certificate);
        if (_completionSettings == null || _certificateGenerator == null)
            throw new InvalidOperationException("Certificate notification services were not registered.");
        var recipient = ResolveRecipient(await _completionSettings.GetReportRecipientEmailAsync());
        if (recipient == null) return false;
        if (certificate.TestSessionId <= 0 || certificate.DiskCardId <= 0)
            throw new InvalidOperationException("A certificate must belong to a persisted disk test.");

        var pdfPath = existingPdfPath ?? await _certificateGenerator.GeneratePdfAsync(certificate);
        if (!File.Exists(pdfPath))
            throw new FileNotFoundException("The generated disk certificate PDF was not found.", pdfPath);
        var pdf = await File.ReadAllBytesAsync(pdfPath, cancellationToken);
        var settings = await _emailSettingsService.GetAsync(cancellationToken);

        try
        {
            var status = $"{certificate.Grade} ({certificate.Score:F0}/100)";
            var locale = ScopeLocale(await ResolveReportLanguageAsync().ConfigureAwait(false));
            var subject = string.Format(
                locale.GetString("Notification.DiskTest.SubjectWithReport", "DiskChecker certificate {0} - {1}"),
                certificate.DiskModel, status);
            var message = new EmailMessage
            {
                ToAddress = recipient,
                Subject = subject,
                HtmlBody = BuildCertificateEmailBody(certificate, null, locale)
            };
            if (settings.IncludeCertificateAttachment)
            {
                ValidatePdf(pdf);
                message.Attachments.Add(new EmailAttachment
                {
                    FileName = Path.GetFileName(pdfPath),
                    Content = pdf,
                    ContentType = "application/pdf"
                });
            }
            await _emailSender.SendAsync(message, cancellationToken);
            LogNotificationWithReportSent(recipient);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogNotificationWithReportFailed(ex, recipient);
            throw;
        }
    }

    private static void ValidatePdf(byte[]? pdf)
    {
        if (pdf is not { Length: > 5 } ||
            pdf[0] != (byte)'%' || pdf[1] != (byte)'P' ||
            pdf[2] != (byte)'D' || pdf[3] != (byte)'F' || pdf[4] != (byte)'-')
            throw new InvalidDataException("The disk certificate PDF is missing or invalid.");
    }

    private string GetResultStatus(SurfaceTestResult result, ILocaleProvider locale)
    {
        return result.ErrorCount == 0
            ? locale.GetString("Notification.Status.Success", "✅ ÚSPĚŠNO")
            : string.Format(CultureInfo.InvariantCulture,
                locale.GetString("Notification.Status.Errors", "⚠️ CHYBY ({0})"),
                result.ErrorCount);
    }

    private async Task<string?> ResolveReportLanguageAsync()
    {
        if (_completionSettings == null) return null;
        try
        {
            var languageTask = _completionSettings.GetReportLanguageAsync();
            if (languageTask == null) return null;
            var language = await languageTask.ConfigureAwait(false);
            return language is "cs" or "en" ? language : null;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        {
            return null;
        }
    }

    private ILocaleProvider ScopeLocale(string? language) =>
        string.IsNullOrWhiteSpace(language) ? _locale : new FixedLocale(_locale, language);

    private sealed class FixedLocale : ILocaleProvider
    {
        private readonly ILocaleProvider _inner;
        private readonly string _language;
        public FixedLocale(ILocaleProvider inner, string language)
        {
            _inner = inner;
            _language = language;
        }
        public string GetString(string key) => _inner.GetString(_language, key, key);
        public string GetString(string key, string fallback) => _inner.GetString(_language, key, fallback);
    }

    private string BuildEmailBody(SurfaceTestResult result, string? diskName, ILocaleProvider locale, bool includeReport = false)
    {
        var success = result.ErrorCount == 0;
        var status = success
            ? locale.GetString("Notification.Email.ResultStatus.Success", "ÚSPĚŠNÝ")
            : locale.GetString("Notification.Email.ResultStatus.WithErrors", "S CHYBAMI");
        var testDuration = result.CompletedAtUtc != default && result.StartedAtUtc != default
            ? (result.CompletedAtUtc - result.StartedAtUtc).TotalMinutes
            : 0;
        var title = locale.GetString("Notification.Email.Title", "🔍 Zpráva o Testu Disku");
        var infoHeading = locale.GetString("Notification.Email.SectionInfo", "Informace o Testu");
        var resultsHeading = locale.GetString("Notification.Email.SectionResults", "Výsledky");
        var diskLabel = locale.GetString("Notification.Email.LabelDisk", "Disk");
        var profileLabel = locale.GetString("Notification.Email.LabelProfile", "Profil");
        var durationLabel = locale.GetString("Notification.Email.LabelDuration", "Trvání");
        var durationValue = string.Format(CultureInfo.InvariantCulture,
            locale.GetString("Notification.Email.DurationValue", "{0} minut"), testDuration);
        var startLabel = locale.GetString("Notification.Email.LabelStartTime", "Čas začátku");
        var testedLabel = locale.GetString("Notification.Email.LabelTested", "Testováno");
        var avgSpeedLabel = locale.GetString("Notification.Email.LabelAvgSpeed", "Průměrná Rychlost");
        var peakSpeedLabel = locale.GetString("Notification.Email.LabelPeakSpeed", "Max. Rychlost");
        var minSpeedLabel = locale.GetString("Notification.Email.LabelMinSpeed", "Min. Rychlost");
        var errorsLabel = locale.GetString("Notification.Email.LabelErrors", "Chyby");
        var samplesLabel = locale.GetString("Notification.Email.LabelSamples", "Vzorky");
        var notesLabel = locale.GetString("Notification.Email.LabelNotes", "Poznámky");
        var reportAttached = locale.GetString("Notification.Email.ReportAttached",
            "Podrobnější zpráva je v příloze PDF.");
        var footerGenerated = locale.GetString("Notification.Email.FooterGenerated",
            "Tato zpráva byla automaticky vygenerována aplikací DiskChecker.");
        var footerContact = locale.GetString("Notification.Email.FooterContact",
            "Pokud máte dotazy, kontaktujte svého správce.");
        var encodedDisk = WebUtility.HtmlEncode(diskName ?? string.Empty);
        var encodedProfile = WebUtility.HtmlEncode(result.Profile.ToString());
        var encodedNotes = WebUtility.HtmlEncode(result.Notes ?? string.Empty);

        var body = $@"
<!DOCTYPE html>
<html>
<head>
    <meta charset='utf-8' />
    <style>
        body {{ font-family: Arial, sans-serif; color: #333; }}
        .container {{ max-width: 600px; margin: 0 auto; padding: 20px; }}
        .header {{ background: #4A90E2; color: white; padding: 20px; border-radius: 8px; text-align: center; margin-bottom: 20px; }}
        .status {{ font-size: 18px; font-weight: bold; margin: 10px 0; }}
        .success {{ color: #28a745; }}
        .error {{ color: #dc3545; }}
        .content {{ background: #f9f9f9; padding: 20px; border-radius: 8px; }}
        .stat-row {{ display: grid; grid-template-columns: 1fr 1fr; margin: 10px 0; padding: 10px; background: white; border-radius: 4px; }}
        .stat-label {{ font-weight: bold; }}
        .footer {{ margin-top: 20px; font-size: 12px; color: #999; }}
    </style>
</head>
<body>
    <div class='container'>
        <div class='header'>
            <h1>{title}</h1>
            <div class='status {(success ? "success" : "error")}'>
                {status}
            </div>
        </div>

        <div class='content'>
            <h2>{infoHeading}</h2>
            {(!string.IsNullOrEmpty(diskName) ? $"<div class='stat-row'><div class='stat-label'>{diskLabel}:</div><div>{encodedDisk}</div></div>" : "")}
            <div class='stat-row'><div class='stat-label'>{profileLabel}:</div><div>{encodedProfile}</div></div>
            <div class='stat-row'><div class='stat-label'>{durationLabel}:</div><div>{durationValue}</div></div>
            <div class='stat-row'><div class='stat-label'>{startLabel}:</div><div>{result.StartedAtUtc:dd.MM.yyyy HH:mm:ss}</div></div>

            <h2>{resultsHeading}</h2>
            <div class='stat-row'><div class='stat-label'>{testedLabel}:</div><div>{FormatBytes(result.TotalBytesTested)}</div></div>
            <div class='stat-row'><div class='stat-label'>{avgSpeedLabel}:</div><div>{result.AverageSpeedMbps:F1} MB/s</div></div>
            <div class='stat-row'><div class='stat-label'>{peakSpeedLabel}:</div><div>{result.PeakSpeedMbps:F1} MB/s</div></div>
            <div class='stat-row'><div class='stat-label'>{minSpeedLabel}:</div><div>{result.MinSpeedMbps:F1} MB/s</div></div>
            <div class='stat-row'><div class='stat-label'>{errorsLabel}:</div><div {(result.ErrorCount > 0 ? "class='error'" : "")}>{result.ErrorCount}</div></div>
            <div class='stat-row'><div class='stat-label'>{samplesLabel}:</div><div>{result.Samples.Count}</div></div>

            {(!string.IsNullOrEmpty(result.Notes) ? $"<h2>{notesLabel}</h2><p>{encodedNotes}</p>" : "")}

            {(includeReport ? $"<p><strong>{reportAttached}</strong></p>" : "")}
        </div>

        <div class='footer'>
            <p>{footerGenerated}</p>
            <p>{footerContact}</p>
        </div>
    </div>
</body>
</html>";

        return body;
    }

    private string BuildCertificateEmailBody(DiskCertificate certificate, SurfaceTestResult? result, ILocaleProvider locale)
    {
        ArgumentNullException.ThrowIfNull(certificate);

        var sb = new StringBuilder();
        sb.Append("<!DOCTYPE html><html><head><meta charset='utf-8' /><style>");
        sb.Append("body{font-family:Segoe UI,Arial,sans-serif;color:#1f2937;background:#f8fafc;margin:0;padding:16px;}");
        sb.Append(".container{max-width:860px;margin:0 auto;background:#fff;border:1px solid #dbe3ee;border-radius:12px;padding:20px;}");
        sb.Append(".header{background:#2A6FD6;color:#fff;padding:16px;border-radius:10px;margin-bottom:16px;}");
        sb.Append(".grid{display:grid;grid-template-columns:1fr 1fr;gap:12px;}");
        sb.Append(".panel{background:#f6f8fb;border:1px solid #e5eaf1;border-radius:8px;padding:12px;}");
        sb.Append(".row{display:grid;grid-template-columns:220px 1fr;gap:8px;padding:4px 0;}");
        sb.Append(".label{font-weight:600;color:#374151;}");
        sb.Append(".value{color:#111827;}");
        sb.Append(".title{font-size:15px;font-weight:700;margin-bottom:8px;color:#0f172a;}");
        sb.Append(".grade{font-size:28px;font-weight:800;margin:0;color:#1f2937;}");
        sb.Append(".foot{margin-top:14px;font-size:12px;color:#6b7280;}");
        sb.Append("</style></head><body><div class='container'>");
        sb.Append("<div class='header'><h2 style='margin:0'>" + locale.GetString("Notification.Email.CertificateSubject", "📄 Certifikát kvality disku") + "</h2><div style='margin-top:6px'>" + locale.GetString("Notification.Email.Subtitle", "DiskChecker - kompletní souhrn výsledků") + "</div></div>");

        sb.Append("<div class='grid'>");
        sb.Append("<div class='panel'><div class='title'>" + locale.GetString("Notification.Section.Identity", "Identita disku") + "</div>");
        AppendRow(sb, locale, locale.GetString("Notification.Label.Model", "Model"), certificate.DiskModel);
        AppendRow(sb, locale, locale.GetString("Notification.Label.SerialNumber", "Sériové číslo"), certificate.SerialNumber);
        AppendRow(sb, locale, locale.GetString("Notification.Label.Capacity", "Kapacita"), certificate.Capacity);
        AppendRow(sb, locale, locale.GetString("Notification.Label.DiskType", "Typ disku"), certificate.DiskType);
        AppendRow(sb, locale, locale.GetString("Notification.Label.Interface", "Rozhraní"), certificate.Interface);
        AppendRow(sb, locale, locale.GetString("Notification.Label.Firmware", "Firmware"), certificate.Firmware);
        AppendRow(sb, locale, locale.GetString("Notification.Label.PowerOnHours", "Provozní hodiny"), certificate.PowerOnHours > 0 ? certificate.PowerOnHours.ToString("#,0", CultureInfo.InvariantCulture) : locale.GetString("Notification.Label.NA", "N/A"));
        AppendRow(sb, locale, locale.GetString("Notification.Label.PowerCycles", "Počet startů"), certificate.PowerCycles > 0 ? certificate.PowerCycles.ToString("#,0", CultureInfo.InvariantCulture) : locale.GetString("Notification.Label.NA", "N/A"));
        AppendRow(sb, locale, locale.GetString("Notification.Label.CertificateNumber", "Číslo certifikátu"), certificate.CertificateNumber);
        AppendRow(sb, locale, locale.GetString("Notification.Label.GeneratedAt", "Generováno"), certificate.GeneratedAt.ToString("dd.MM.yyyy HH:mm"));
        sb.Append("</div>");

        sb.Append("<div class='panel'><div class='title'>" + locale.GetString("Notification.Section.Rating", "Hodnocení") + "</div>");
        sb.Append($"<p class='grade'>" + string.Format(locale.GetString("Notification.Label.GradeScore", "Známka {0} - {1:F0}/100"), WebUtility.HtmlEncode(certificate.Grade), certificate.Score) + "</p>");
        AppendRow(sb, locale, locale.GetString("Notification.Label.HealthStatus", "Stav"), certificate.HealthStatus);
        AppendRow(sb, locale, locale.GetString("Notification.Label.TestType", "Typ testu"), certificate.TestType);
        AppendRow(sb, locale, locale.GetString("Notification.Label.TestDuration", "Délka testu"), certificate.TestDuration.ToString(@"hh\:mm\:ss"));
        AppendRow(sb, locale, locale.GetString("Notification.Label.Smart", "SMART"), certificate.SmartPassed ? locale.GetString("Notification.Label.SmartOk", "✅ V pořádku") : locale.GetString("Notification.Label.SmartWarning", "⚠️ Varování"));
        AppendRow(sb, locale, locale.GetString("Notification.Label.Recommendation", "Doporučení"), certificate.Recommended ? locale.GetString("Notification.Label.Recommended", "✅ Doporučeno") : locale.GetString("Notification.Label.NotRecommended", "⚠️ Nedoporučeno"));
        sb.Append("</div>");
        sb.Append("</div>");

        sb.Append("<div class='panel' style='margin-top:12px'><div class='title'>" + locale.GetString("Notification.Section.Performance", "Výkon testu") + "</div>");
        // Do not invent 0 MB/s samples for a seek-only or read-only test.
        var seekOnly = certificate.TestType.Contains("Seek", StringComparison.OrdinalIgnoreCase);
        var hasWrite = !seekOnly && !certificate.IsReadOnlyTest &&
            (certificate.AvgWriteSpeed > 0 || certificate.MaxWriteSpeed > 0);
        var hasRead = !seekOnly && (certificate.AvgReadSpeed > 0 || certificate.MaxReadSpeed > 0);
        AppendRow(sb, locale, locale.GetString("Notification.Label.AvgWriteSpeed", "Průměrný zápis"), hasWrite ? $"{certificate.AvgWriteSpeed:F1} MB/s" : "N/A");
        AppendRow(sb, locale, locale.GetString("Notification.Label.MaxWriteSpeed", "Maximální zápis"), hasWrite ? $"{certificate.MaxWriteSpeed:F1} MB/s" : "N/A");
        AppendRow(sb, locale, locale.GetString("Notification.Label.AvgReadSpeed", "Průměrné čtení"), hasRead ? $"{certificate.AvgReadSpeed:F1} MB/s" : "N/A");
        AppendRow(sb, locale, locale.GetString("Notification.Label.MaxReadSpeed", "Maximální čtení"), hasRead ? $"{certificate.MaxReadSpeed:F1} MB/s" : "N/A");
        AppendRow(sb, locale, locale.GetString("Notification.Label.TemperatureRange", "Rozsah teplot"), certificate.TemperatureRange);
        AppendRow(sb, locale, locale.GetString("Notification.Label.ErrorCount", "Počet chyb"),
            Math.Max(certificate.ErrorCount, certificate.SeekErrorCount ?? 0).ToString(CultureInfo.InvariantCulture));
        if (result != null)
            AppendRow(sb, locale, locale.GetString("Notification.Label.Samples", "Vzorky"), result.Samples.Count.ToString(CultureInfo.InvariantCulture));
        sb.Append("</div>");

        sb.Append("<div class='panel' style='margin-top:12px'><div class='title'>" + locale.GetString("Notification.Section.SmartSummary", "SMART souhrn") + "</div>");
        AppendRow(sb, locale, locale.GetString("Notification.Label.ReallocatedSectors", "Realokované sektory"), certificate.ReallocatedSectors.ToString(CultureInfo.InvariantCulture));
        AppendRow(sb, locale, locale.GetString("Notification.Label.PendingSectors", "Čekající sektory"), certificate.PendingSectors.ToString(CultureInfo.InvariantCulture));
        if (!string.IsNullOrWhiteSpace(certificate.Notes))
        {
            AppendRow(sb, locale, locale.GetString("Notification.Label.Notes", "Poznámky"), certificate.Notes!);
        }
        sb.Append("</div>");

        sb.Append("<div class='foot'>" + locale.GetString("Notification.Footer", "Tento e-mail obsahuje kompletní certifikační souhrn. PDF příloha je volitelná dle nastavení.") + "</div>");
        sb.Append("</div></body></html>");
        return sb.ToString();
    }

    private void AppendRow(StringBuilder sb, ILocaleProvider locale, string label, string? value)
    {
        sb.Append("<div class='row'>");
        sb.Append($"<div class='label'>{WebUtility.HtmlEncode(label)}:</div>");
        var missing = locale.GetString("Notification.Label.NA", "N/A");
        sb.Append($"<div class='value'>{WebUtility.HtmlEncode(string.IsNullOrWhiteSpace(value) ? missing : value)}</div>");
        sb.Append("</div>");
    }

    private static string FormatBytes(long bytes)
    {
        string[] sizes = { "B", "KB", "MB", "GB", "TB" };
        int i = 0;
        double b = bytes;
        while (b >= 1024 && i < sizes.Length - 1)
        {
            b /= 1024;
            i++;
        }
        return $"{b:F1} {sizes[i]}";
    }

    private static string? ResolveRecipient(string? preferredRecipient)
    {
        // A configured sender is never an implicit notification recipient.
        // Mail is sent only to the explicitly configured destination.
        return string.IsNullOrWhiteSpace(preferredRecipient) ? null : preferredRecipient.Trim();
    }

}
