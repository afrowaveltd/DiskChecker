using System;
using System.Text;
using DiskChecker.Core.Interfaces;

namespace DiskChecker.Tests;

/// <summary>Reversible test double. Never accesses or alters the user's system keyring.</summary>
internal sealed class TestSecretProtector : ISecretProtector
{
    public bool Available { get; set; } = true;
    public bool CorruptResolve { get; set; }
    public string BackendName => "test";
    public bool IsAvailable(out string? unavailableReason)
    {
        unavailableReason = Available ? null : "Systémové úložiště test není dostupné.";
        return Available;
    }

    public SecretProtectionResult Protect(string? plaintext, string scope)
    {
        if (string.IsNullOrEmpty(plaintext)) return new SecretProtectionResult(true, string.Empty, null);
        if (!Available) return new SecretProtectionResult(false, null, "Systémové úložiště test není dostupné; nainstalujte/odemkněte klíčenku.");
        return new SecretProtectionResult(true,
            "keyring:v1:" + Convert.ToBase64String(Encoding.UTF8.GetBytes(plaintext)), null);
    }

    public SecretResolutionResult Resolve(string? storedValue, string scope)
    {
        if (string.IsNullOrEmpty(storedValue)) return new SecretResolutionResult(true, string.Empty, false, null);
        if (storedValue.StartsWith("keyring:v1:", StringComparison.Ordinal))
        {
            if (CorruptResolve || !Available)
                return new SecretResolutionResult(false, null, false, "Chráněný řetězec nelze dešifrovat.");
            try
            {
                return new SecretResolutionResult(true,
                    Encoding.UTF8.GetString(Convert.FromBase64String(storedValue["keyring:v1:".Length..])), false, null);
            }
            catch (FormatException)
            {
                return new SecretResolutionResult(false, null, false, "Chráněný řetězec je poškozený.");
            }
        }
        return new SecretResolutionResult(true, storedValue, true, null);
    }

    public bool Delete(string? protectedValue) => true;
}
