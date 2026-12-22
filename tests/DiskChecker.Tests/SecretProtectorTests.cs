using System;
using System.Collections.Generic;
using System.Linq;
using DiskChecker.Infrastructure.Security;
using Xunit;

namespace DiskChecker.Tests;

public sealed class SecretProtectorTests
{
    private static LinuxSecretServiceProtector CreateLinux(
        List<(IReadOnlyList<string> Args, string? Stdin)> calls,
        Func<IReadOnlyList<string>, string?, SecretToolResult> handler,
        bool available = true) =>
        new((file, args, stdin, _) =>
        {
            calls.Add((args, stdin));
            return handler(args, stdin);
        }, _ => available, "secret-tool");

    [Fact]
    public void WindowsDpapi_RoundTripsAndIsolatesScopes()
    {
        if (!OperatingSystem.IsWindows()) return;
        var protector = new WindowsDpapiSecretProtector();

        var protectedResult = protector.Protect("smtp-app-password", "email.smtp.password");

        Assert.True(protectedResult.Success);
        Assert.StartsWith(SystemSecretProtector.DpapiPrefix, protectedResult.ProtectedValue);
        Assert.DoesNotContain("smtp-app-password", protectedResult.ProtectedValue);
        var resolved = protector.Resolve(protectedResult.ProtectedValue, "email.smtp.password");
        Assert.True(resolved.Success);
        Assert.Equal("smtp-app-password", resolved.Value);
        Assert.False(resolved.IsLegacyPlaintext);

        var wrongScope = protector.Resolve(protectedResult.ProtectedValue, "database.connection");
        Assert.False(wrongScope.Success);
        Assert.Null(wrongScope.Value);
    }

    [Fact]
    public void WindowsDpapi_TamperedCiphertextRefusesInsteadOfReturningBlob()
    {
        if (!OperatingSystem.IsWindows()) return;
        var protector = new WindowsDpapiSecretProtector();
        var protectedValue = protector.Protect("secret", "email.smtp.password").ProtectedValue!;
        var tampered = protectedValue[..^4] + "AAAA";

        var resolved = protector.Resolve(tampered, "email.smtp.password");

        Assert.False(resolved.Success);
        Assert.Null(resolved.Value);
        Assert.False(resolved.IsLegacyPlaintext);
    }

    [Fact]
    public void WindowsDpapi_LegacyPlaintextIsFlaggedAndCrossPlatformMarkerRefused()
    {
        if (!OperatingSystem.IsWindows()) return;
        var protector = new WindowsDpapiSecretProtector();

        var legacy = protector.Resolve("old-plain-password", "email.smtp.password");
        Assert.True(legacy.Success);
        Assert.True(legacy.IsLegacyPlaintext);
        Assert.Equal("old-plain-password", legacy.Value);

        var cross = protector.Resolve("keyring:v1:email.smtp.password:abc", "email.smtp.password");
        Assert.False(cross.Success);
        Assert.Null(cross.Value);
    }

    [Fact]
    public void LinuxSecretService_ProtectStoresViaStdinAndLookupRestores()
    {
        var calls = new List<(IReadOnlyList<string> Args, string? Stdin)>();
        var protector = CreateLinux(calls, (args, _) =>
        {
            if (args[0] == "store") return new SecretToolResult(0, "", "");
            if (args[0] == "lookup") return new SecretToolResult(0, "s3cr3t\n", "");
            return new SecretToolResult(0, "", "");
        });

        var stored = protector.Protect("s3cr3t", "email.smtp.password");

        Assert.True(stored.Success);
        Assert.StartsWith("keyring:v1:email.smtp.password:", stored.ProtectedValue);
        Assert.Equal("s3cr3t", calls.Single().Stdin);
        Assert.DoesNotContain("s3cr3t", calls.Single().Args);

        var resolved = protector.Resolve(stored.ProtectedValue, "email.smtp.password");
        Assert.True(resolved.Success);
        Assert.Equal("s3cr3t", resolved.Value);
        Assert.False(resolved.IsLegacyPlaintext);
        Assert.Equal("lookup", calls[1].Args[0]);
        Assert.Contains("email.smtp.password", calls[1].Args);
    }

    [Fact]
    public void LinuxSecretService_UnavailableGivesActionableErrorAndNoPlaintextFallback()
    {
        var calls = new List<(IReadOnlyList<string> Args, string? Stdin)>();
        var protector = CreateLinux(calls, (_, _) => new SecretToolResult(0, "", ""), available: false);

        Assert.False(protector.IsAvailable(out var reason));
        Assert.Contains("libsecret", reason, StringComparison.OrdinalIgnoreCase);

        var stored = protector.Protect("secret", "email.smtp.password");
        Assert.False(stored.Success);
        Assert.Null(stored.ProtectedValue);
        Assert.Contains("secret-tool", stored.ErrorMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(calls);

        var resolved = protector.Resolve("keyring:v1:email.smtp.password:abc", "email.smtp.password");
        Assert.False(resolved.Success);
        Assert.Null(resolved.Value);

        var legacy = protector.Resolve("legacy-secret", "email.smtp.password");
        Assert.True(legacy.Success);
        Assert.True(legacy.IsLegacyPlaintext);
    }

    [Fact]
    public void LinuxSecretService_StoreFailureDoesNotFallBackToPlaintext()
    {
        var calls = new List<(IReadOnlyList<string> Args, string? Stdin)>();
        var protector = CreateLinux(calls, (_, _) => new SecretToolResult(1, "", "No such secret collection"));

        var result = protector.Protect("secret", "email.smtp.password");

        Assert.False(result.Success);
        Assert.Null(result.ProtectedValue);
        Assert.Contains("No such secret collection", result.ErrorMessage);
    }

    [Fact]
    public void LinuxSecretService_DeleteClearsKeyringEntryAndParsesScope()
    {
        var calls = new List<(IReadOnlyList<string> Args, string? Stdin)>();
        var protector = CreateLinux(calls, (_, _) => new SecretToolResult(0, "", ""));

        Assert.True(protector.Delete("keyring:v1:database.connection:abc123"));
        Assert.Equal("clear", calls.Single().Args[0]);
        Assert.Contains("database.connection", calls.Single().Args);
        Assert.Contains("abc123", calls.Single().Args);
    }

    [Fact]
    public void SystemProtector_ResolvesLegacyPlaintextAsLegacy()
    {
        var fake = new FakeSecretProtector();
        var protector = new SystemSecretProtector(fake);

        var resolved = protector.Resolve("plain-old", "scope");

        Assert.True(resolved.Success);
        Assert.True(resolved.IsLegacyPlaintext);
        Assert.Equal("plain-old", resolved.Value);
    }

    private sealed class FakeSecretProtector : DiskChecker.Core.Interfaces.ISecretProtector
    {
        public string BackendName => "fake";
        public bool IsAvailable(out string? unavailableReason) { unavailableReason = null; return true; }
        public DiskChecker.Core.Interfaces.SecretProtectionResult Protect(string? plaintext, string scope) =>
            new(true, "fake:" + plaintext, null);
        public DiskChecker.Core.Interfaces.SecretResolutionResult Resolve(string? storedValue, string scope) =>
            new(true, storedValue, true, null);
        public bool Delete(string? protectedValue) => true;
    }
}
