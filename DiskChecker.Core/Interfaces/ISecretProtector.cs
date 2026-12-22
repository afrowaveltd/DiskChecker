namespace DiskChecker.Core.Interfaces;

/// <summary>Result of protecting a secret for at-rest storage.</summary>
public sealed record SecretProtectionResult(bool Success, string? ProtectedValue, string? ErrorMessage);

/// <summary>Result of resolving an at-rest secret value.</summary>
public sealed record SecretResolutionResult(
    bool Success,
    string? Value,
    bool IsLegacyPlaintext,
    string? ErrorMessage);

/// <summary>
/// Protects secrets at rest with the operating system facility (Windows DPAPI,
/// Linux Secret Service). Implementations must never silently store plaintext
/// when protection is requested or expose an unreadable protected blob as a secret.
/// </summary>
public interface ISecretProtector
{
    /// <summary>Human-readable backend name for diagnostics and About UI.</summary>
    string BackendName { get; }

    /// <summary>Checks whether the platform secret backend is usable right now.</summary>
    bool IsAvailable(out string? unavailableReason);

    /// <summary>Protects a secret; an empty secret is stored as an empty value.</summary>
    SecretProtectionResult Protect(string? plaintext, string scope);

    /// <summary>
    /// Resolves a stored value. Unrecognized plaintext is returned with
    /// <see cref="SecretResolutionResult.IsLegacyPlaintext"/> set so callers can migrate it.
    /// </summary>
    SecretResolutionResult Resolve(string? storedValue, string scope);

    /// <summary>Removes a previously protected secret from the OS backend when applicable.</summary>
    bool Delete(string? protectedValue);
}
