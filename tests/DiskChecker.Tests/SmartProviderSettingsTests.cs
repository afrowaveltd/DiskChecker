using System;
using System.Reflection;
using System.Threading.Tasks;
using DiskChecker.Core.Interfaces;
using DiskChecker.Infrastructure.Hardware;
using Microsoft.Extensions.Logging;
using NSubstitute;
using Xunit;

namespace DiskChecker.Tests;

public sealed class SmartProviderSettingsTests
{
    [Fact]
    public async Task ApplyPersistedAppliesCacheTtlAndProbeTimeout()
    {
        var settings = Substitute.For<ISettingsService>();
        settings.GetSmartCacheTtlMinutesAsync().Returns(25);
        settings.GetSmartProbeTimeoutSecondsAsync().Returns(42);
        var provider = Substitute.For<IAdvancedSmartaProvider>();

        var ct = TestContext.Current.CancellationToken;
        await SmartProviderSettings.ApplyPersistedAsync(provider, settings, ct);

        await provider.Received(1).SetCacheTtlMinutesAsync(25, Arg.Any<System.Threading.CancellationToken>());
        await provider.Received(1).SetProbeTimeoutSecondsAsync(42, Arg.Any<System.Threading.CancellationToken>());
    }

    [Fact]
    public async Task WindowsAndLinuxProvidersStoreClampedRuntimeValues()
    {
        IAdvancedSmartaProvider[] providers =
        [
            new WindowsSmartaProvider((ILogger<WindowsSmartaProvider>?)null),
            new LinuxSmartaProvider((ILogger<LinuxSmartaProvider>?)null)
        ];

        foreach (var provider in providers)
        {
            var ct = TestContext.Current.CancellationToken;
            await provider.SetCacheTtlMinutesAsync(0, ct);
            await provider.SetProbeTimeoutSecondsAsync(0, ct);
            Assert.Equal(TimeSpan.FromMinutes(1), ReadTimeSpan(provider, "_cacheTtl"));
            Assert.Equal(TimeSpan.FromSeconds(1), ReadTimeSpan(provider, "_probeTimeout"));

            await provider.SetCacheTtlMinutesAsync(7, ct);
            await provider.SetProbeTimeoutSecondsAsync(9999, ct);
            Assert.Equal(TimeSpan.FromMinutes(7), ReadTimeSpan(provider, "_cacheTtl"));
            Assert.Equal(TimeSpan.FromSeconds(600), ReadTimeSpan(provider, "_probeTimeout"));
        }
    }

    private static TimeSpan ReadTimeSpan(object target, string fieldName)
    {
        var field = target.GetType().GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException($"{fieldName} not found on {target.GetType().Name}");
        return (TimeSpan)field.GetValue(target)!;
    }
}
