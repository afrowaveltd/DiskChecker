using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using DiskChecker.Application.Services;
using DiskChecker.Core.Interfaces;
using DiskChecker.Core.Models;
using DiskChecker.Core.Services;
using DiskChecker.UI.Avalonia.Services;
using DiskChecker.UI.Avalonia.Services.Interfaces;
using DiskChecker.UI.Avalonia.ViewModels;
using NSubstitute;
using Xunit;

namespace DiskChecker.Tests;

public sealed class ReportSelectionIntegrityTests
{
    [Fact]
    public async Task CertificateExportKeepsOriginalIdentityAfterSelectionChanges()
    {
        var repo = Substitute.For<IDiskCardRepository>();
        var generator = Substitute.For<ICertificateGenerator>();
        var first = new DiskCertificate { Id = 1, DiskCardId = 10, CertificateNumber = "A" };
        var second = new DiskCertificate { Id = 2, DiskCardId = 20, CertificateNumber = "B" };
        repo.GetCertificateAsync(1).Returns(first);
        repo.GetCertificateAsync(2).Returns(second);
        var pending = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        generator.GeneratePdfAsync(first).Returns(_ => pending.Task);
        var vm = new CertificateBrowserViewModel(repo, Substitute.For<INavigationService>(),
            Substitute.For<IDialogService>(), generator, Substitute.For<ISelectedDiskService>());
        vm.SelectedListItem = new CertificateListItem { Id = 1 };
        Assert.Same(first, vm.SelectedCertificate);

        var export = vm.ExportPdfCommand.ExecuteAsync(null);
        vm.SelectedListItem = new CertificateListItem { Id = 2 };
        Assert.Same(second, vm.SelectedCertificate);
        pending.SetResult("first.pdf");
        await export;

        Assert.Equal("first.pdf", first.PdfPath);
        Assert.True(first.PdfGenerated);
        Assert.False(second.PdfGenerated);
        await repo.Received(1).UpdateCertificateAsync(first);
        await repo.DidNotReceive().UpdateCertificateAsync(second);
    }

    [Fact]
    public async Task PendingOrMissingCertificateDoesNotExposePreviousDetail()
    {
        var repo = Substitute.For<IDiskCardRepository>();
        var first = new DiskCertificate { Id = 1, DiskCardId = 10, CertificateNumber = "A" };
        repo.GetCertificateAsync(1).Returns(first);
        var pending = new TaskCompletionSource<DiskCertificate?>(TaskCreationOptions.RunContinuationsAsynchronously);
        repo.GetCertificateAsync(2).Returns(_ => pending.Task);
        var vm = new CertificateBrowserViewModel(repo, Substitute.For<INavigationService>(),
            Substitute.For<IDialogService>(), Substitute.For<ICertificateGenerator>(),
            Substitute.For<ISelectedDiskService>());
        vm.SelectedListItem = new CertificateListItem { Id = 1 };
        Assert.Same(first, vm.SelectedCertificate);
        vm.SelectedListItem = new CertificateListItem { Id = 2 };
        Assert.Null(vm.SelectedCertificate);
        Assert.False(vm.HasSelectedCertificate);
        pending.SetResult(null);
        for (int i = 0; i < 200 && vm.IsLoading; i++)
            await Task.Delay(5, TestContext.Current.CancellationToken);
        Assert.False(vm.IsLoading);
        Assert.Null(vm.SelectedCertificate);
    }

    [Fact]
    public async Task DeleteReportUsesConfirmedIdentityAndUpdatesBothLists()
    {
        var repo = Substitute.For<IDiskCardRepository>();
        var dialog = Substitute.For<IDialogService>();
        repo.GetAllAsync().Returns(Task.FromResult(new List<DiskCard>()));
        repo.GetTestSessionWithoutSamplesAsync(1).Returns(new TestSession { Id = 1, DiskCardId = 10 });
        var confirmation = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        dialog.ShowDangerConfirmationAsync(Arg.Any<string>(), Arg.Any<string>()).Returns(_ => confirmation.Task);
        var vm = CreateReportViewModel(repo, dialog);
        var first = new TestReportItem { Id = 1, DiskCardId = 10, Title = "First" };
        var second = new TestReportItem { Id = 2, DiskCardId = 20, Title = "Second" };
        vm.Reports = new System.Collections.ObjectModel.ObservableCollection<TestReportItem> { first, second };
        vm.SelectedReport = first;

        var deletion = vm.DeleteReportCommand.ExecuteAsync(null);
        vm.SelectedReport = second;
        confirmation.SetResult(true);
        await deletion;

        await repo.Received(1).DeleteTestSessionAsync(1);
        await repo.DidNotReceive().DeleteTestSessionAsync(2);
        Assert.Same(second, Assert.Single(vm.Reports));
        Assert.Same(second, Assert.Single(vm.FilteredReports));
        Assert.Same(second, vm.SelectedReport);
    }

    [Fact]
    public async Task DeleteReportCancellationDoesNotTouchDatabaseOrList()
    {
        var repo = Substitute.For<IDiskCardRepository>();
        var dialog = Substitute.For<IDialogService>();
        repo.GetAllAsync().Returns(Task.FromResult(new List<DiskCard>()));
        dialog.ShowDangerConfirmationAsync(Arg.Any<string>(), Arg.Any<string>()).Returns(Task.FromResult(false));
        var vm = CreateReportViewModel(repo, dialog);
        var item = new TestReportItem { Id = 1, DiskCardId = 10, Title = "First" };
        vm.Reports = new System.Collections.ObjectModel.ObservableCollection<TestReportItem> { item };
        vm.SelectedReport = item;
        await vm.DeleteReportCommand.ExecuteAsync(null);
        await repo.DidNotReceive().DeleteTestSessionAsync(Arg.Any<int>());
        Assert.Same(item, Assert.Single(vm.FilteredReports));
    }

    private static ReportViewModel CreateReportViewModel(IDiskCardRepository repo, IDialogService dialog)
    {
        var generator = Substitute.For<ICertificateGenerator>();
        return new ReportViewModel(repo, dialog, Substitute.For<INavigationService>(), generator,
            new ReportDocumentState(), new CertificateExportService(generator, repo),
            Substitute.For<ISelectedDiskService>());
    }
}
