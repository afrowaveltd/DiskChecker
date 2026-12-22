using DiskChecker.Core.Interfaces;
using DiskChecker.Core.Models;
using DiskChecker.Core.Services;
using DiskChecker.TUI.Screens;
using DiskChecker.TUI.Services;
using DiskChecker.Tui.Tests.Support;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace DiskChecker.Tui.Tests;

public sealed class AbsoluteDestructiveScreenTests
{
    private static TestHarness CreateHarness(
        FakeSmartaProvider provider,
        FakeSanitizationService sanitization,
        FakeSeekExecutor seekExecutor,
        out FakeDiskDetectionService detection,
        FakePowerManagementService? power = null)
    {
        var fakeDetection = new FakeDiskDetectionService();
        fakeDetection.Drives.Add(FakeDiskDetectionService.Sample());
        detection = fakeDetection;
        var powerService = power ?? new FakePowerManagementService();

        return TestHarness.Create(configure: services =>
        {
            services.RemoveAll<ISmartaProvider>();
            services.AddSingleton<ISmartaProvider>(provider);
            services.RemoveAll<IDiskDetectionService>();
            services.AddSingleton<IDiskDetectionService>(fakeDetection);
            services.RemoveAll<IDiskSanitizationService>();
            services.AddSingleton<IDiskSanitizationService>(sanitization);
            services.RemoveAll<ISeekTestExecutor>();
            services.AddSingleton<ISeekTestExecutor>(seekExecutor);
            services.RemoveAll<IPowerManagementService>();
            services.AddSingleton<IPowerManagementService>(powerService);
        });
    }

    private static AbsoluteDestructiveScreen CreateScreen() => new()
    {
        Cooldown = TimeSpan.Zero,
        FullStrokeSeeks = 5,
        RandomSeeks = 5,
        SkipSeeks = 5,
    };

    [Fact]
    public async Task FullWorkflowRunsAllPhasesAndPersistsCertificate()
    {
        var sanitization = new FakeSanitizationService();
        using var harness = CreateHarness(
            new FakeSmartaProvider { Data = FakeSmartaProvider.Sample() },
            sanitization,
            new FakeSeekExecutor(),
            out var detection);

        harness.Context.Selection.SelectedDisk = detection.Drives[0];
        harness.Io.EnqueueChoice("start");
        harness.Io.EnqueueConfirm(true);
        harness.Io.EnqueueChoice("back");

        var screen = CreateScreen();
        var result = await screen.ShowAsync(harness.Context, TestContext.Current.CancellationToken);

        Assert.Equal(ScreenAction.Back, result.Action);
        Assert.Equal(2, sanitization.SanitizeCalls);
        // Without a separate post-test approval no new filesystem is created.
        Assert.Equal(0, sanitization.PartitionCalls);
        Assert.NotNull(harness.Io.LastProgress);
        Assert.Equal(100, harness.Io.LastProgress!.Percent, 3);

        var progress = harness.Io.LastProgress!.Snapshot();
        Assert.Equal(8, progress.Phases.Count);
        Assert.All(progress.Phases, phase => Assert.NotEqual(TuiPhaseState.Pending, phase.State));
    }

    [Fact]
    public async Task DestructiveWorkflowStartsAndRestoresPowerSession()
    {
        var power = new FakePowerManagementService();
        using var harness = CreateHarness(
            new FakeSmartaProvider { Data = FakeSmartaProvider.Sample() },
            new FakeSanitizationService(),
            new FakeSeekExecutor(),
            out var detection,
            power);
        harness.Context.Selection.SelectedDisk = detection.Drives[0];
        harness.Io.EnqueueChoice("start");
        harness.Io.EnqueueConfirm(true);
        harness.Io.EnqueueChoice("back");

        await CreateScreen().ShowAsync(harness.Context, TestContext.Current.CancellationToken);

        Assert.Equal(1, power.BeginCalls);
        Assert.Equal(1, power.RestoreCalls);
        Assert.Equal(1, power.DisposeCalls);
        Assert.Equal(0, power.ActiveCount);
        Assert.Contains("Aktivováno řízení napájení", harness.Io.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AbortedSeekStopsAbsoluteWorkflowAndShowsUsbAdvice()
    {
        var sanitization = new FakeSanitizationService();
        var seek = new FakeSeekExecutor
        {
            ReturnAbortedResult = true,
            AbortedFailureKind = DiskFailureKind.DeviceDisappeared,
            AbortedFailureSide = DiskFailureSide.UsbBridgeOrCable,
            AbortedAdviceKey = DiskFailureClassifier.AdviceUsbDisconnected,
            AbortedNotes = "Seek test aborted at sample 3: DeviceDisappeared",
        };
        using var harness = CreateHarness(
            new FakeSmartaProvider { Data = FakeSmartaProvider.Sample() },
            sanitization,
            seek,
            out var detection);
        var disk = detection.Drives[0];
        disk.BusType = CoreBusType.Usb;
        harness.Context.Selection.SelectedDisk = disk;
        harness.Io.EnqueueChoice("start");
        harness.Io.EnqueueConfirm(true);
        harness.Io.EnqueueChoice("back");

        var screen = CreateScreen();
        await screen.ShowAsync(harness.Context, TestContext.Current.CancellationToken);

        Assert.Equal(1, sanitization.SanitizeCalls);
        Assert.Equal(0, sanitization.PartitionCalls);
        Assert.Contains("Seek test selhal", harness.Io.Output, StringComparison.Ordinal);
        Assert.Contains("USB", harness.Io.Output, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Test selhal", harness.Io.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task FailedDestructiveWorkflowStillRestoresPowerSession()
    {
        var power = new FakePowerManagementService();
        using var harness = CreateHarness(
            new FakeSmartaProvider { Data = FakeSmartaProvider.Sample() },
            new FakeSanitizationService { ThrowOnSanitize = true },
            new FakeSeekExecutor(),
            out var detection,
            power);
        harness.Context.Selection.SelectedDisk = detection.Drives[0];
        harness.Io.EnqueueChoice("start");
        harness.Io.EnqueueConfirm(true);
        harness.Io.EnqueueChoice("back");

        await CreateScreen().ShowAsync(harness.Context, TestContext.Current.CancellationToken);

        Assert.Equal(1, power.BeginCalls);
        Assert.Equal(1, power.RestoreCalls);
        Assert.Equal(1, power.DisposeCalls);
        Assert.Equal(0, power.ActiveCount);
        Assert.Contains("simulované selhání", harness.Io.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PowerWarningIsSurfacedAndWorkflowContinues()
    {
        var power = new FakePowerManagementService { WarningMessage = "sleep inhibitor unavailable" };
        using var harness = CreateHarness(
            new FakeSmartaProvider { Data = FakeSmartaProvider.Sample() },
            new FakeSanitizationService(),
            new FakeSeekExecutor(),
            out var detection,
            power);
        harness.Context.Selection.SelectedDisk = detection.Drives[0];
        harness.Io.EnqueueChoice("start");
        harness.Io.EnqueueConfirm(true);
        harness.Io.EnqueueChoice("back");

        await CreateScreen().ShowAsync(harness.Context, TestContext.Current.CancellationToken);

        Assert.Equal(1, power.BeginCalls);
        Assert.Equal(1, power.RestoreCalls);
        Assert.Contains("sleep inhibitor unavailable", harness.Io.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CompletedTest_FormatsOnlyAfterSeparateExplicitConfirmation()
    {
        var sanitization = new FakeSanitizationService();
        using var harness = CreateHarness(
            new FakeSmartaProvider { Data = FakeSmartaProvider.Sample() },
            sanitization,
            new FakeSeekExecutor(),
            out var detection);

        harness.Context.Selection.SelectedDisk = detection.Drives[0];
        harness.Io.EnqueueChoice("start");
        harness.Io.EnqueueConfirm(true); // permit destructive test
        harness.Io.EnqueueConfirm(true); // opt into post-test filesystem
        harness.Io.EnqueueConfirm(true); // separately confirm irreversible GPT format
        harness.Io.EnqueueChoice("back");

        await CreateScreen().ShowAsync(harness.Context, TestContext.Current.CancellationToken);

        Assert.Equal(2, sanitization.SanitizeCalls);
        Assert.Equal(1, sanitization.PartitionCalls);
    }

    [Fact]
    public async Task CompletedTest_RejectingFinalFormatConfirmationDoesNotCreatePartition()
    {
        var sanitization = new FakeSanitizationService();
        using var harness = CreateHarness(
            new FakeSmartaProvider { Data = FakeSmartaProvider.Sample() },
            sanitization,
            new FakeSeekExecutor(),
            out var detection);

        harness.Context.Selection.SelectedDisk = detection.Drives[0];
        harness.Io.EnqueueChoice("start");
        harness.Io.EnqueueConfirm(true); // destructive test
        harness.Io.EnqueueConfirm(true); // preparation menu
        harness.Io.EnqueueConfirm(false); // refuse actual formatter
        harness.Io.EnqueueChoice("back");

        await CreateScreen().ShowAsync(harness.Context, TestContext.Current.CancellationToken);

        Assert.Equal(2, sanitization.SanitizeCalls);
        Assert.Equal(0, sanitization.PartitionCalls);
    }

    [Fact]
    public async Task WorkflowRequiresConfirmation()
    {
        var sanitization = new FakeSanitizationService();
        using var harness = CreateHarness(
            new FakeSmartaProvider { Data = FakeSmartaProvider.Sample() },
            sanitization,
            new FakeSeekExecutor(),
            out var detection);

        harness.Context.Selection.SelectedDisk = detection.Drives[0];
        harness.Io.EnqueueChoice("start");
        harness.Io.EnqueueConfirm(false);
        harness.Io.EnqueueChoice("back");

        var screen = CreateScreen();
        await screen.ShowAsync(harness.Context, TestContext.Current.CancellationToken);

        Assert.Equal(0, sanitization.SanitizeCalls);
        Assert.Contains("Potvrzení destruktivního testu", harness.Io.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SystemDiskIsRefused()
    {
        var sanitization = new FakeSanitizationService();
        using var harness = CreateHarness(
            new FakeSmartaProvider { Data = FakeSmartaProvider.Sample() },
            sanitization,
            new FakeSeekExecutor(),
            out var detection);

        var drive = FakeDiskDetectionService.Sample();
        drive.IsSystemDisk = true;
        detection.Drives[0] = drive;
        harness.Context.Selection.SelectedDisk = drive;
        harness.Io.EnqueueChoice("start");
        harness.Io.EnqueueChoice("back");

        var screen = CreateScreen();
        await screen.ShowAsync(harness.Context, TestContext.Current.CancellationToken);

        Assert.Equal(0, sanitization.SanitizeCalls);
    }

    [Fact]
    public async Task MissingDiskSelectionStopsImmediately()
    {
        var sanitization = new FakeSanitizationService();
        using var harness = CreateHarness(
            new FakeSmartaProvider(),
            sanitization,
            new FakeSeekExecutor(),
            out _);

        harness.Io.EnqueueChoice("back");

        var screen = CreateScreen();
        var result = await screen.ShowAsync(harness.Context, TestContext.Current.CancellationToken);

        Assert.Equal(ScreenAction.Back, result.Action);
        Assert.Contains("vyberte disk", harness.Io.Output, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ChangedDiskIdentityAbortsBeforeDestructiveSanitization()
    {
        var sanitization = new FakeSanitizationService();
        using var harness = CreateHarness(
            new FakeSmartaProvider { Data = FakeSmartaProvider.Sample() },
            sanitization,
            new FakeSeekExecutor(),
            out var detection);

        var original = detection.Drives[0];
        harness.Context.Selection.SelectedDisk = original;
        // The selected/displayed disk was swapped for another unit at the same path
        // before the workflow started; the fresh identity guard must refuse I/O.
        detection.Drives[0] = FakeDiskDetectionService.Sample(
            path: original.Path, name: original.Name, size: original.TotalSize);
        detection.Drives[0].SerialNumber = "SWAPPED-FIXTURE-9999";

        harness.Io.EnqueueChoice("start");
        harness.Io.EnqueueConfirm(true);
        harness.Io.EnqueueChoice("back");

        await CreateScreen().ShowAsync(harness.Context, TestContext.Current.CancellationToken);

        Assert.Equal(0, sanitization.SanitizeCalls);
        Assert.Equal(0, sanitization.PartitionCalls);
        Assert.Contains("refused", harness.Io.Output, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task SanitizationFailureAbortsTheWorkflowButKeepsTheUi()
    {
        var sanitization = new FakeSanitizationService { ThrowOnSanitize = true };
        using var harness = CreateHarness(
            new FakeSmartaProvider { Data = FakeSmartaProvider.Sample() },
            sanitization,
            new FakeSeekExecutor(),
            out var detection);

        harness.Context.Selection.SelectedDisk = detection.Drives[0];
        harness.Io.EnqueueChoice("start");
        harness.Io.EnqueueConfirm(true);
        harness.Io.EnqueueChoice("back");

        var screen = CreateScreen();
        var result = await screen.ShowAsync(harness.Context, TestContext.Current.CancellationToken);

        Assert.Equal(ScreenAction.Back, result.Action);
        Assert.Contains("Test selhal", harness.Io.Output, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("simulované selhání zařízení", harness.Io.Output, StringComparison.OrdinalIgnoreCase);
    }
}
