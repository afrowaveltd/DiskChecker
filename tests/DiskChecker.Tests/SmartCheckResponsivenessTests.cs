using System;
using System.Threading.Tasks;
using DiskChecker.Application.Services;
using DiskChecker.Core.Interfaces;
using DiskChecker.Core.Models;
using DiskChecker.UI.Avalonia.Services.Interfaces;
using DiskChecker.UI.Avalonia.ViewModels;
using NSubstitute;
using Xunit;

namespace DiskChecker.Tests;

public sealed class SmartCheckResponsivenessTests
{
    private static CoreDriveInfo Drive(string path) => new()
    {
        Path = path,
        Name = "Test disk",
        BusType = CoreBusType.Sata,
        SupportsSmart = true
    };

    [Fact]
    public async Task SupersededSmartLoadCannotClearLatestLoadingStateAndNavigationIsNotBlocked()
    {
        var first = new TaskCompletionSource<SmartaData?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var second = new TaskCompletionSource<SmartaData?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var provider = Substitute.For<ISmartaProvider>();
        provider.GetSmartaDataAsync(@"\\.\PHYSICALDRIVE9", Arg.Any<System.Threading.CancellationToken>())
            .Returns(first.Task);
        provider.GetSmartaDataAsync(@"\\.\PHYSICALDRIVE8", Arg.Any<System.Threading.CancellationToken>())
            .Returns(second.Task);
        provider.LastOperationWasPermissionDenied.Returns(false);

        var vm = new SmartCheckViewModel(
            provider,
            Substitute.For<IDiskDetectionService>(),
            Substitute.For<IQualityCalculator>(),
            Substitute.For<IDialogService>(),
            Substitute.For<ISelectedDiskService>(),
            Substitute.For<ISettingsService>(),
            new DiskCardTestService(null!, Substitute.For<IQualityCalculator>(), null, Substitute.For<ICertificateGenerator>()),
            Substitute.For<INavigationService>());

        vm.SelectedDisk = new DiskStatusCardItem { Drive = Drive(@"\\.\PHYSICALDRIVE9"), DisplayName = "First" };
        Assert.True(vm.IsLoadingSmartData);
        Assert.True(vm.IsChecking);
        Assert.False(vm.IsNavigationBlocked);

        vm.SelectedDisk = new DiskStatusCardItem { Drive = Drive(@"\\.\PHYSICALDRIVE8"), DisplayName = "Second" };

        // Old load completes after the new one started: it must not clear the new load's indicators.
        first.SetResult(null);
        await Task.Delay(50, TestContext.Current.CancellationToken);
        Assert.True(vm.IsLoadingSmartData);
        Assert.True(vm.IsChecking);

        second.SetResult(null);
        for (var i = 0; i < 40 && vm.IsLoadingSmartData; i++)
            await Task.Delay(25, TestContext.Current.CancellationToken);

        Assert.False(vm.IsLoadingSmartData);
        Assert.False(vm.IsChecking);
        Assert.Null(vm.CurrentSmartData);
    }

    [Fact]
    public void MissingSmartDataShowsDashesInsteadOfFakeZeros()
    {
        var vm = new SmartCheckViewModel(
            Substitute.For<ISmartaProvider>(),
            Substitute.For<IDiskDetectionService>(),
            Substitute.For<IQualityCalculator>(),
            Substitute.For<IDialogService>(),
            Substitute.For<ISelectedDiskService>(),
            Substitute.For<ISettingsService>(),
            new DiskCardTestService(null!, Substitute.For<IQualityCalculator>(), null, Substitute.For<ICertificateGenerator>()),
            Substitute.For<INavigationService>());

        Assert.Null(vm.CurrentSmartData);
        Assert.Equal("-", vm.ReallocatedSectors);
        Assert.Equal("-", vm.PendingSectors);
        Assert.Equal("-", vm.UncorrectableErrors);
        Assert.Equal("-", vm.NvMeMediaErrors);
        Assert.Equal("-", vm.NvMeUnsafeShutdowns);
    }
}
