using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using DiskChecker.Core.Interfaces;
using DiskChecker.Core.Models;
using DiskChecker.UI.Avalonia.Services;
using DiskChecker.UI.Avalonia.Services.Interfaces;
using DiskChecker.UI.Avalonia.ViewModels;
using NSubstitute;
using Xunit;

namespace DiskChecker.Tests;

[Collection("Seek UI")]
public sealed class CertificateSelectionConsistencyTests(SeekUiFixture fixture)
{
    [Fact]
    public Task LinkedCertificateSessionFromAnotherCardIsIgnored()
        => fixture.Session.Dispatch(async () =>
        {
            var repository = Substitute.For<IDiskCardRepository>();
            var generator = Substitute.For<ICertificateGenerator>();
            var selection = new SelectedDiskService { SelectedCertificateId = 31 };
            var vm = new CertificateViewModel(generator, repository, Substitute.For<INavigationService>(),
                Substitute.For<IDialogService>(), selection);
            var cardA = new DiskCard
            {
                Id = 10, DevicePath = "/dev/card-a", ModelName = "Card A", SerialNumber = "SERIAL-A", Capacity = 1000
            };
            var cardB = new DiskCard
            {
                Id = 20, DevicePath = "/dev/card-b", ModelName = "Card B", SerialNumber = "SERIAL-B", Capacity = 2000
            };
            var certificate = new DiskCertificate
            {
                Id = 31, DiskCardId = 10, TestSessionId = 99, CertificateNumber = "LINKED-A",
                Grade = "B", Score = 80, TestType = "FullRead"
            };
            var foreignSession = new TestSession
            {
                Id = 99, DiskCardId = 20, TestType = TestType.Seek, StartedAt = DateTime.UtcNow
            };
            repository.GetCertificateAsync(31).Returns(certificate);
            repository.GetTestSessionWithoutSamplesAsync(99).Returns(foreignSession);
            repository.GetByIdAsync(10).Returns(cardA);
            repository.GetByIdAsync(20).Returns(cardB);
            repository.GetTestSessionsAsync(10).Returns(Task.FromResult(new List<TestSession>()));

            var method = typeof(CertificateViewModel).GetMethod("LoadCertificateAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
            await (Task)method.Invoke(vm, null)!;

            Assert.Equal("LINKED-A", vm.Certificate?.CertificateNumber);
            Assert.Equal("/dev/card-a", selection.SelectedDisk?.Path);
            var sessionField = typeof(CertificateViewModel).GetField("_selectedSession", BindingFlags.Instance | BindingFlags.NonPublic)!;
            Assert.Null(sessionField.GetValue(vm));
        }, CancellationToken.None);

    [Fact]
    public Task LegacyCertificateDoesNotBorrowUnrelatedSelectedSession()
        => fixture.Session.Dispatch(async () =>
        {
            var repository = Substitute.For<IDiskCardRepository>();
            var generator = Substitute.For<ICertificateGenerator>();
            var selection = new SelectedDiskService { SelectedCertificateId = 30, SelectedTestSessionId = 99 };
            var dialog = Substitute.For<IDialogService>();
            var nav = Substitute.For<INavigationService>();

            var cardA = new DiskCard
            {
                Id = 10, DevicePath = "/dev/card-a", ModelName = "Card A", SerialNumber = "SERIAL-A", Capacity = 1000
            };
            var cardB = new DiskCard
            {
                Id = 20, DevicePath = "/dev/card-b", ModelName = "Card B", SerialNumber = "SERIAL-B", Capacity = 2000
            };
            var certificateA = new DiskCertificate
            {
                Id = 30, DiskCardId = 10, TestSessionId = 0, CertificateNumber = "LEGACY-A",
                Grade = "A", Score = 90, TestType = "FullRead"
            };
            var unrelatedSession = new TestSession
            {
                Id = 99, DiskCardId = 20, TestType = TestType.Seek, StartedAt = DateTime.UtcNow
            };
            repository.GetCertificateAsync(30).Returns(certificateA);
            repository.GetByIdAsync(10).Returns(cardA);
            repository.GetByIdAsync(20).Returns(cardB);
            repository.GetTestSessionWithoutSamplesAsync(99).Returns(unrelatedSession);
            repository.GetTestSessionsAsync(10).Returns(Task.FromResult(new List<TestSession>
            {
                new() { Id = 21, DiskCardId = 10, TestType = TestType.FullRead, StartedAt = DateTime.UtcNow }
            }));
            repository.GetTestSessionsAsync(20).Returns(Task.FromResult(new List<TestSession> { unrelatedSession }));
            generator.GenerateCertificateAsync(Arg.Any<TestSession>(), Arg.Any<DiskCard>())
                .Returns(Task.FromResult(new DiskCertificate { DiskCardId = 10, CertificateNumber = "GENERATED" }));

            var vm = new CertificateViewModel(generator, repository, nav, dialog, selection);
            var method = typeof(CertificateViewModel).GetMethod("LoadCertificateAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
            await (Task)method.Invoke(vm, null)!;

            Assert.Equal("LEGACY-A", vm.Certificate?.CertificateNumber);
            Assert.Equal("/dev/card-a", selection.SelectedDisk?.Path);
            Assert.Null(vm.SelectedSessionItem);
            var sessionField = typeof(CertificateViewModel).GetField("_selectedSession", BindingFlags.Instance | BindingFlags.NonPublic)!;
            Assert.Null(sessionField.GetValue(vm));
            await repository.DidNotReceive().GetTestSessionWithoutSamplesAsync(99);
        }, CancellationToken.None);
}
