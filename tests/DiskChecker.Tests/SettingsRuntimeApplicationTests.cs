using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DiskChecker.Application.Services;
using DiskChecker.Core.Interfaces;
using DiskChecker.Core.Models;
using DiskChecker.UI.Avalonia.Services;
using DiskChecker.UI.Avalonia.Services.Interfaces;
using DiskChecker.UI.Avalonia.ViewModels;
using NSubstitute;
using Xunit;

namespace DiskChecker.Tests;

public sealed class SettingsRuntimeApplicationTests
{
    [Fact]
    public async Task SavingSettingsAppliesSmartCacheTtlAndProbeTimeoutToProvider()
    {
        string directory = Directory.CreateTempSubdirectory("dc-settings-runtime-").FullName;
        try
        {
            var settings = new SettingsService(directory);
            var dialog = Substitute.For<IDialogService>();
            var backup = Substitute.For<IBackupService>();
            backup.GetAvailableBackupsAsync()
                .Returns(Task.FromResult<IEnumerable<IBackupService.BackupInfo>>(Array.Empty<IBackupService.BackupInfo>()));
            var smtp = Substitute.For<IEmailSettingsService>();
            smtp.GetAsync(Arg.Any<CancellationToken>())
                .Returns(Task.FromResult(new EmailSettings { IncludeCertificateAttachment = true }));
            var provider = Substitute.For<IAdvancedSmartaProvider>();
            var vm = new SettingsViewModel(settings, dialog, backup, new LocaleService(),
                Substitute.For<IDiskCacheService>(), Substitute.For<INavigationService>(),
                smtp, Substitute.For<IEmailSender>(), provider);

            await vm.SettingsLoadTask;
            vm.SmartCacheTtlMinutes = 42;
            vm.SmartProbeTimeoutSeconds = 33;
            await vm.SaveSettingsCommand.ExecuteAsync(null);

            await provider.Received(1).SetCacheTtlMinutesAsync(42, Arg.Any<CancellationToken>());
            await provider.Received(1).SetProbeTimeoutSecondsAsync(33, Arg.Any<CancellationToken>());
            Assert.Equal(42, await settings.GetSmartCacheTtlMinutesAsync());
            Assert.Equal(33, await settings.GetSmartProbeTimeoutSecondsAsync());
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
