using DiskChecker.Core.Services;
using Xunit;

namespace DiskChecker.Tests;

public sealed class SystemMemoryTests
{
    [Theory]
    [InlineData("MemTotal:       16384000 kB\nMemFree: 100 kB\n", 16384000L * 1024)]
    [InlineData("memtotal: 1024 kb", 1024L * 1024)]
    [InlineData("", 0)]
    [InlineData("MemFree: 1024 kB", 0)]
    [InlineData(null, 0)]
    public void ParseMemInfoTotalBytes_ParsesLinuxMemTotalOrReturnsUnknown(string? text, long expected)
    {
        Assert.Equal(expected, SystemMemory.ParseMemInfoTotalBytes(text));
    }

    [Fact]
    public void GetTotalPhysicalBytes_ReturnsPositiveValueOnSupportedHost()
    {
        var bytes = SystemMemory.GetTotalPhysicalBytes();
        Assert.True(bytes > 0);
        Assert.True(bytes >= 128L * 1024 * 1024);
    }
}
