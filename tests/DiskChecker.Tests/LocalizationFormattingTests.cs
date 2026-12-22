using DiskChecker.UI.Avalonia.Services;
using Xunit;

namespace DiskChecker.Tests;

public sealed class LocalizationFormattingTests
{
    [Fact]
    public void LegacyExMessagePlaceholderIsReplacedWithActualDetail()
    {
        var service = new LocaleService();
        var text = service.Get("Error.Generic", "disk exploded");

        Assert.Contains("disk exploded", text);
        Assert.DoesNotContain("{ex.Message}", text);
    }

    [Fact]
    public void TestFailedDialogTemplateIncludesErrorDetail()
    {
        var service = new LocaleService();
        var text = service.Get("Common.TestFailedWith", "InvalidOperationException: boom");

        Assert.Contains("InvalidOperationException: boom", text);
    }

    [Fact]
    public void DestructiveTestErrorTemplateIncludesErrorDetail()
    {
        var service = new LocaleService();
        var text = service.Get("DestructiveTest.Error", "IOException: write failed");

        Assert.Contains("IOException: write failed", text);
        Assert.DoesNotContain("{0}", text);
    }
}
