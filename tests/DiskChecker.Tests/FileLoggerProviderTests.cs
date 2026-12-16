using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using DiskChecker.Application.Logging;
using DiskChecker.Application.Services;
using Microsoft.Extensions.Logging;
using Xunit;

#pragma warning disable CA1848 // Direct logger extensions are intentional in tests.

namespace DiskChecker.Tests;

public sealed class FileLoggerProviderTests
{
    [Fact]
    public async Task ProviderHonoursEnableLoggingAndLogLevelLive()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"DiskCheckerLogs_{Guid.NewGuid():N}");
        try
        {
            var settings = new SettingsService(directory);
            using var provider = new FileLoggerProvider(
                settings.LogDirectory,
                () => settings.LoggingEnabled,
                () => settings.LogLevelName);
            var logger = provider.CreateLogger("DiskChecker.Tests");

            await settings.SetEnableLoggingAsync(true);
            await settings.SetLogLevelAsync("Information");
            logger.LogInformation("synthetic-info-marker");

            var logFile = Directory.GetFiles(settings.LogDirectory, "*.log").Single();
            var firstContent = File.ReadAllText(logFile);
            Assert.Contains("synthetic-info-marker", firstContent, StringComparison.Ordinal);
            Assert.Contains("[Information]", firstContent, StringComparison.Ordinal);
            Assert.Contains("DiskChecker.Tests", firstContent, StringComparison.Ordinal);

            await settings.SetEnableLoggingAsync(false);
            logger.LogError("hidden-when-disabled-marker");
            Assert.DoesNotContain("hidden-when-disabled-marker",
                File.ReadAllText(logFile), StringComparison.Ordinal);

            await settings.SetEnableLoggingAsync(true);
            await settings.SetLogLevelAsync("Warning");
            logger.LogInformation("skipped-information-marker");
            logger.LogWarning("written-warning-marker");
            var levelContent = File.ReadAllText(logFile);
            Assert.DoesNotContain("skipped-information-marker", levelContent, StringComparison.Ordinal);
            Assert.Contains("written-warning-marker", levelContent, StringComparison.Ordinal);

            await settings.SetLogLevelAsync("not-a-level");
            logger.LogInformation("fallback-information-marker");
            Assert.Contains("fallback-information-marker",
                File.ReadAllText(logFile), StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }
}
