using DiskChecker.Infrastructure.Hardware.Sanitization;
using Xunit;

namespace DiskChecker.Tests;

public sealed class UsbReadIdentityTests
{
    [Theory]
    [InlineData("MEDIA-1234", 1024, "MEDIA-1234", 1024, true)]
    [InlineData("BRIDGE-1234", 1024, "MEDIA-1234", 1024, false)]
    [InlineData("MEDIA-1234", 1024, "MEDIA-1234", 2048, false)]
    [InlineData("MEDIA-1234", 2048, "MEDIA-1234", 2048, false)]
    [InlineData("00000000", 1024, "00000000", 1024, false)]
    [InlineData("UNKNOWN", 1024, "UNKNOWN", 1024, false)]
    [InlineData(null, 1024, "MEDIA-1234", 1024, false)]
    public void ReopenRequiresMediaSerialAndCapacityFromOriginalHandleAndFreshSmart(
        string? nativeSerial, long nativeCapacity, string? smartSerial, long smartCapacity, bool allowed)
    {
        var identity = UsbReadIdentity.Bind(nativeSerial, nativeCapacity, smartSerial, smartCapacity, 1024);
        Assert.Equal(allowed, identity is not null);
        if (identity is null) return;
        Assert.True(identity.Matches("MEDIA-1234", 1024));
        Assert.False(identity.Matches("OTHER-1234", 1024));
        Assert.False(identity.Matches("MEDIA-1234", 2048));
    }
}
