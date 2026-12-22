using DiskChecker.Core.Interfaces;
using DiskChecker.Core.Models;
using DiskChecker.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace DiskChecker.Application.Services;

/// <summary>
/// Loads and persists SMTP settings. The SMTP password is protected at rest with the
/// OS secret facility (Windows DPAPI or Linux Secret Service); legacy plaintext values
/// are migrated transparently when protection is available and never silently replaced
/// with a dangerous fallback when it is not.
/// </summary>
public class EmailSettingsService : IEmailSettingsService
{
    private const string PasswordScope = "email.smtp.password";

    private readonly DiskCheckerDbContext _dbContext;
    private readonly IOptions<EmailSettings> _defaults;
    private readonly ISecretProtector _secrets;

    /// <summary>
    /// Initializes a new instance of the <see cref="EmailSettingsService"/> class.
    /// </summary>
    /// <param name="dbContext">Database context.</param>
    /// <param name="defaults">Default settings from configuration.</param>
    /// <param name="secretProtector">Optional OS secret protector (defaults to the platform implementation).</param>
    public EmailSettingsService(
        DiskCheckerDbContext dbContext,
        IOptions<EmailSettings> defaults,
        ISecretProtector? secretProtector = null)
    {
        _dbContext = dbContext;
        _defaults = defaults;
        _secrets = secretProtector ?? new DiskChecker.Infrastructure.Security.SystemSecretProtector();
    }

    /// <inheritdoc />
    public async Task<EmailSettings> GetAsync(CancellationToken cancellationToken = default)
    {
        var record = await _dbContext.EmailSettings.SingleOrDefaultAsync(cancellationToken);
        if (record != null)
        {
            return await MapAndMigrateAsync(record, cancellationToken);
        }

        var fallback = _defaults.Value ?? new EmailSettings();
        await SaveAsync(fallback, cancellationToken);
        return fallback;
    }

    /// <inheritdoc />
    public async Task SaveAsync(EmailSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var record = await _dbContext.EmailSettings.SingleOrDefaultAsync(cancellationToken);
        var existed = record != null;
        var previousStoredPassword = record?.Password;
        if (record == null)
        {
            record = new EmailSettingsRecord { Id = Guid.NewGuid() };
            _dbContext.EmailSettings.Add(record);
        }

        string storedPassword;
        if (string.IsNullOrEmpty(settings.Password))
        {
            storedPassword = string.Empty;
        }
        else
        {
            var protectedPassword = _secrets.Protect(settings.Password, PasswordScope);
            if (!protectedPassword.Success || string.IsNullOrEmpty(protectedPassword.ProtectedValue))
            {
                throw new InvalidOperationException(
                    protectedPassword.ErrorMessage ??
                    "Tajemství se nepodařilo bezpečně uložit do systémového úložiště; heslo nebylo zapsáno.");
            }

            storedPassword = protectedPassword.ProtectedValue;
        }

        record.Host = settings.Host;
        record.Port = settings.Port;
        record.UseSsl = settings.UseSsl;
        record.AllowInsecureSmtp = settings.AllowInsecureSmtp;
        record.UserName = settings.UserName;
        record.Password = storedPassword;
        record.FromName = settings.FromName;
        record.FromAddress = settings.FromAddress;
        record.IncludeCertificateAttachment = settings.IncludeCertificateAttachment;
        record.UpdatedAtUtc = DateTime.UtcNow;

        await _dbContext.SaveChangesAsync(cancellationToken);

        // Only remove the previous keyring entry after the new value is durably saved.
        if (existed && !string.IsNullOrEmpty(previousStoredPassword) &&
            !string.Equals(previousStoredPassword, storedPassword, StringComparison.Ordinal) &&
            IsProtectedEnvelope(previousStoredPassword))
        {
            _secrets.Delete(previousStoredPassword);
        }
    }

    private async Task<EmailSettings> MapAndMigrateAsync(EmailSettingsRecord record, CancellationToken cancellationToken)
    {
        var settings = new EmailSettings
        {
            Host = record.Host,
            Port = record.Port,
            UseSsl = record.UseSsl,
            AllowInsecureSmtp = record.AllowInsecureSmtp,
            UserName = record.UserName,
            Password = string.Empty,
            FromName = record.FromName ?? "DiskChecker",
            FromAddress = record.FromAddress,
            IncludeCertificateAttachment = record.IncludeCertificateAttachment
        };

        if (string.IsNullOrEmpty(record.Password))
        {
            return settings;
        }

        var resolved = _secrets.Resolve(record.Password, PasswordScope);
        if (!resolved.Success)
        {
            // Never expose an unreadable protected blob as if it were a password.
            settings.SecretStorageWarning = resolved.ErrorMessage ??
                "Uložené SMTP heslo se nepodařilo bezpečně načíst; zadejte jej znovu.";
            return settings;
        }

        settings.Password = resolved.Value ?? string.Empty;
        if (resolved.IsLegacyPlaintext && !string.IsNullOrEmpty(resolved.Value))
        {
            var migrated = _secrets.Protect(resolved.Value, PasswordScope);
            if (migrated.Success && !string.IsNullOrEmpty(migrated.ProtectedValue))
            {
                record.Password = migrated.ProtectedValue;
                record.UpdatedAtUtc = DateTime.UtcNow;
                await _dbContext.SaveChangesAsync(cancellationToken);
            }
            else
            {
                settings.SecretStorageWarning = migrated.ErrorMessage ??
                    "Systémové úložiště tajemství není dostupné; stávající SMTP heslo zůstalo nechráněné. " +
                    "Nainstalujte/odemkněte systémovou klíčenku a uložte nastavení znovu.";
            }
        }

        return settings;
    }

    private static bool IsProtectedEnvelope(string value) =>
        value.StartsWith(DiskChecker.Infrastructure.Security.SystemSecretProtector.DpapiPrefix, StringComparison.Ordinal) ||
        value.StartsWith(DiskChecker.Infrastructure.Security.SystemSecretProtector.KeyringPrefix, StringComparison.Ordinal);
}
