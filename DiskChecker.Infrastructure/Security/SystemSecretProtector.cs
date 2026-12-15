using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using DiskChecker.Core.Interfaces;

namespace DiskChecker.Infrastructure.Security;

internal sealed record SecretToolResult(int ExitCode, string StandardOutput, string StandardError);

internal delegate SecretToolResult SecretToolRunner(
    string fileName, IReadOnlyList<string> arguments, string? stdin, CancellationToken cancellationToken);

/// <summary>
/// Selects the platform secret backend: Windows DPAPI current-user scope, or
/// Linux Secret Service via the libsecret <c>secret-tool</c> helper.
/// </summary>
public sealed class SystemSecretProtector : ISecretProtector
{
    public const string DpapiPrefix = "dpapi:v1:";
    public const string KeyringPrefix = "keyring:v1:";

    private readonly ISecretProtector _backend;

    public SystemSecretProtector()
    {
        if (OperatingSystem.IsWindows())
        {
            _backend = new WindowsDpapiSecretProtector();
        }
        else if (OperatingSystem.IsLinux())
        {
            _backend = new LinuxSecretServiceProtector();
        }
        else
        {
            _backend = new UnsupportedSecretProtector();
        }
    }

    internal SystemSecretProtector(ISecretProtector backend)
    {
        _backend = backend ?? throw new ArgumentNullException(nameof(backend));
    }

    public string BackendName => _backend.BackendName;

    public bool IsAvailable(out string? unavailableReason) => _backend.IsAvailable(out unavailableReason);

    public SecretProtectionResult Protect(string? plaintext, string scope) => _backend.Protect(plaintext, scope);

    public SecretResolutionResult Resolve(string? storedValue, string scope) => _backend.Resolve(storedValue, scope);

    public bool Delete(string? protectedValue) => _backend.Delete(protectedValue);

    internal static bool IsRecognizedEnvelope(string? value) =>
        value != null && (value.StartsWith(DpapiPrefix, StringComparison.Ordinal) ||
                          value.StartsWith(KeyringPrefix, StringComparison.Ordinal));
}

internal sealed class UnsupportedSecretProtector : ISecretProtector
{
    private const string Reason =
        "Systémové úložiště tajemství není na této platformě podporováno. Tajemství nelze bezpečně uložit.";

    public string BackendName => "unsupported";

    public bool IsAvailable(out string? unavailableReason)
    {
        unavailableReason = Reason;
        return false;
    }

    public SecretProtectionResult Protect(string? plaintext, string scope) =>
        string.IsNullOrEmpty(plaintext)
            ? new SecretProtectionResult(true, string.Empty, null)
            : new SecretProtectionResult(false, null, Reason);

    public SecretResolutionResult Resolve(string? storedValue, string scope)
    {
        if (string.IsNullOrEmpty(storedValue))
            return new SecretResolutionResult(true, string.Empty, false, null);
        if (SystemSecretProtector.IsRecognizedEnvelope(storedValue))
            return new SecretResolutionResult(false, null, false, Reason);
        return new SecretResolutionResult(true, storedValue, true, null);
    }

    public bool Delete(string? protectedValue) => true;
}

/// <summary>Windows DPAPI (current user) implementation; no plaintext fallback.</summary>
internal sealed class WindowsDpapiSecretProtector : ISecretProtector
{
    private const int CryptProtectUiForbidden = 0x1;

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob
    {
        public int Size;
        public IntPtr Data;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptProtectData(
        ref DataBlob dataIn, string? description, ref DataBlob entropy,
        IntPtr reserved, IntPtr prompt, int flags, out DataBlob dataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptUnprotectData(
        ref DataBlob dataIn, IntPtr description, ref DataBlob entropy,
        IntPtr reserved, IntPtr prompt, int flags, out DataBlob dataOut);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr LocalFree(IntPtr memory);

    public string BackendName => "Windows DPAPI (current user)";

    public bool IsAvailable(out string? unavailableReason)
    {
        if (!OperatingSystem.IsWindows())
        {
            unavailableReason = "Windows DPAPI je dostupné pouze na Windows.";
            return false;
        }

        unavailableReason = null;
        return true;
    }

    public SecretProtectionResult Protect(string? plaintext, string scope)
    {
        if (string.IsNullOrEmpty(plaintext))
            return new SecretProtectionResult(true, string.Empty, null);
        if (!OperatingSystem.IsWindows())
            return new SecretProtectionResult(false, null, "Windows DPAPI je dostupné pouze na Windows.");

        var plainBytes = Encoding.UTF8.GetBytes(plaintext);
        var entropyBytes = BuildEntropy(scope);
        var inputPtr = Marshal.AllocHGlobal(plainBytes.Length);
        var entropyPtr = Marshal.AllocHGlobal(entropyBytes.Length);
        DataBlob output = default;
        try
        {
            Marshal.Copy(plainBytes, 0, inputPtr, plainBytes.Length);
            Marshal.Copy(entropyBytes, 0, entropyPtr, entropyBytes.Length);
            var input = new DataBlob { Size = plainBytes.Length, Data = inputPtr };
            var entropy = new DataBlob { Size = entropyBytes.Length, Data = entropyPtr };
            if (!CryptProtectData(ref input, "DiskChecker", ref entropy, IntPtr.Zero, IntPtr.Zero,
                    CryptProtectUiForbidden, out output))
            {
                var error = new Win32Exception(Marshal.GetLastWin32Error()).Message;
                return new SecretProtectionResult(false, null,
                    $"Windows DPAPI nedokázalo ochránit tajemství: {error}. Tajemství nebylo uloženo.");
            }

            var protectedBytes = new byte[output.Size];
            Marshal.Copy(output.Data, protectedBytes, 0, output.Size);
            return new SecretProtectionResult(true,
                SystemSecretProtector.DpapiPrefix + Convert.ToBase64String(protectedBytes), null);
        }
        finally
        {
            if (output.Data != IntPtr.Zero) LocalFree(output.Data);
            Marshal.FreeHGlobal(inputPtr);
            Marshal.FreeHGlobal(entropyPtr);
            Array.Clear(plainBytes);
        }
    }

    public SecretResolutionResult Resolve(string? storedValue, string scope)
    {
        if (string.IsNullOrEmpty(storedValue))
            return new SecretResolutionResult(true, string.Empty, false, null);
        if (storedValue.StartsWith(SystemSecretProtector.KeyringPrefix, StringComparison.Ordinal))
            return new SecretResolutionResult(false, null, false,
                "Tajemství bylo uloženo v Linux Secret Service a nelze jej na Windows dešifrovat. Zadejte jej znovu.");
        if (!storedValue.StartsWith(SystemSecretProtector.DpapiPrefix, StringComparison.Ordinal))
            return new SecretResolutionResult(true, storedValue, true, null);
        if (!OperatingSystem.IsWindows())
            return new SecretResolutionResult(false, null, false, "Windows DPAPI je dostupné pouze na Windows.");

        byte[] protectedBytes;
        try
        {
            protectedBytes = Convert.FromBase64String(storedValue[SystemSecretProtector.DpapiPrefix.Length..]);
        }
        catch (FormatException)
        {
            return new SecretResolutionResult(false, null, false,
                "Uložené tajemství má poškozený formát; zadejte jej znovu.");
        }

        var entropyBytes = BuildEntropy(scope);
        var inputPtr = Marshal.AllocHGlobal(protectedBytes.Length);
        var entropyPtr = Marshal.AllocHGlobal(entropyBytes.Length);
        DataBlob output = default;
        try
        {
            Marshal.Copy(protectedBytes, 0, inputPtr, protectedBytes.Length);
            Marshal.Copy(entropyBytes, 0, entropyPtr, entropyBytes.Length);
            var input = new DataBlob { Size = protectedBytes.Length, Data = inputPtr };
            var entropy = new DataBlob { Size = entropyBytes.Length, Data = entropyPtr };
            if (!CryptUnprotectData(ref input, IntPtr.Zero, ref entropy, IntPtr.Zero, IntPtr.Zero,
                    CryptProtectUiForbidden, out output))
            {
                var error = new Win32Exception(Marshal.GetLastWin32Error()).Message;
                return new SecretResolutionResult(false, null, false,
                    $"Uložené tajemství se nepodařilo dešifrovat přes Windows DPAPI: {error}. Zadejte jej znovu.");
            }

            var plainBytes = new byte[output.Size];
            Marshal.Copy(output.Data, plainBytes, 0, output.Size);
            var value = Encoding.UTF8.GetString(plainBytes);
            Array.Clear(plainBytes);
            return new SecretResolutionResult(true, value, false, null);
        }
        finally
        {
            if (output.Data != IntPtr.Zero) LocalFree(output.Data);
            Marshal.FreeHGlobal(inputPtr);
            Marshal.FreeHGlobal(entropyPtr);
        }
    }

    public bool Delete(string? protectedValue) => true;

    private static byte[] BuildEntropy(string scope) =>
        Encoding.UTF8.GetBytes("DiskChecker.Secret.v1:" + (scope ?? string.Empty));
}

/// <summary>
/// Linux Secret Service backend using libsecret's secret-tool. Secrets are passed to
/// stdin (never command-line arguments) and never written to files by DiskChecker.
/// </summary>
internal sealed class LinuxSecretServiceProtector : ISecretProtector
{
    private const string ExecutableName = "secret-tool";
    private static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(8);

    private readonly SecretToolRunner _runner;
    private readonly Func<string, bool> _executableExists;
    private readonly string _executablePath;

    public LinuxSecretServiceProtector()
        : this(DefaultRunner, name => FindOnPath(name) != null, ExecutableName)
    {
    }

    internal LinuxSecretServiceProtector(
        SecretToolRunner runner,
        Func<string, bool>? executableExists = null,
        string executablePath = ExecutableName)
    {
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
        _executableExists = executableExists ?? (name => FindOnPath(name) != null);
        _executablePath = executablePath;
    }

    public string BackendName => "Linux Secret Service (libsecret / secret-tool)";

    public bool IsAvailable(out string? unavailableReason)
    {
        if (!_executableExists(_executablePath))
        {
            unavailableReason = UnavailableMessage;
            return false;
        }

        unavailableReason = null;
        return true;
    }

    public SecretProtectionResult Protect(string? plaintext, string scope)
    {
        if (string.IsNullOrEmpty(plaintext))
            return new SecretProtectionResult(true, string.Empty, null);
        if (!TryValidateScope(scope, out var scopeError))
            return new SecretProtectionResult(false, null, scopeError);
        if (!IsAvailable(out var reason))
            return new SecretProtectionResult(false, null, reason);

        var id = Guid.NewGuid().ToString("N");
        var args = new[]
        {
            "store", "--label", $"DiskChecker {scope}", "application", "DiskChecker", "scope", scope!, "id", id
        };
        var result = Run(args, plaintext);
        if (result.ExitCode != 0)
        {
            return new SecretProtectionResult(false, null,
                $"Linux Secret Service odmítla uložit tajemství ({Describe(result)}). " +
                "Odemkněte uživatelskou klíčenku nebo nastavte běžící D-Bus Secret Service. Tajemství nebylo uloženo.");
        }

        return new SecretProtectionResult(true, SystemSecretProtector.KeyringPrefix + scope + ":" + id, null);
    }

    public SecretResolutionResult Resolve(string? storedValue, string scope)
    {
        if (string.IsNullOrEmpty(storedValue))
            return new SecretResolutionResult(true, string.Empty, false, null);
        if (storedValue.StartsWith(SystemSecretProtector.DpapiPrefix, StringComparison.Ordinal))
            return new SecretResolutionResult(false, null, false,
                "Tajemství bylo chráněno Windows DPAPI a nelze jej na Linuxu dešifrovat. Zadejte jej znovu.");
        if (!storedValue.StartsWith(SystemSecretProtector.KeyringPrefix, StringComparison.Ordinal))
            return new SecretResolutionResult(true, storedValue, true, null);
        if (!TryParseReference(storedValue, out var refScope, out var id))
            return new SecretResolutionResult(false, null, false,
                "Uložený odkaz na tajemství v klíčence má poškozený formát; zadejte tajemství znovu.");
        if (!string.Equals(refScope, scope, StringComparison.Ordinal))
            return new SecretResolutionResult(false, null, false,
                "Uložený odkaz na tajemství náleží jinému nastavení; zadejte tajemství znovu.");
        if (!IsAvailable(out var reason))
            return new SecretResolutionResult(false, null, false, reason);

        var result = Run(new[] { "lookup", "application", "DiskChecker", "scope", refScope, "id", id }, null);
        if (result.ExitCode != 0 || string.IsNullOrEmpty(result.StandardOutput))
        {
            return new SecretResolutionResult(false, null, false,
                $"Tajemství se nepodařilo načíst z Linux Secret Service ({Describe(result)}). " +
                "Odemkněte uživatelskou klíčenku nebo zadejte tajemství znovu.");
        }

        return new SecretResolutionResult(true, result.StandardOutput.TrimEnd('\r', '\n'), false, null);
    }

    public bool Delete(string? protectedValue)
    {
        if (string.IsNullOrEmpty(protectedValue) ||
            !protectedValue.StartsWith(SystemSecretProtector.KeyringPrefix, StringComparison.Ordinal) ||
            !TryParseReference(protectedValue, out var scope, out var id))
        {
            return true;
        }

        if (!IsAvailable(out _)) return false;
        var result = Run(new[] { "clear", "application", "DiskChecker", "scope", scope, "id", id }, null);
        return result.ExitCode == 0;
    }

    internal static bool TryParseReference(string value, out string scope, out string id)
    {
        scope = string.Empty;
        id = string.Empty;
        var payload = value[SystemSecretProtector.KeyringPrefix.Length..];
        var separator = payload.IndexOf(':');
        if (separator <= 0 || separator == payload.Length - 1) return false;
        scope = payload[..separator];
        id = payload[(separator + 1)..];
        return TryValidateScope(scope, out _) && id.All(c => char.IsLetterOrDigit(c) || c == '-');
    }

    private static bool TryValidateScope(string? scope, out string? error)
    {
        if (string.IsNullOrWhiteSpace(scope) ||
            !scope.All(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '_'))
        {
            error = "Neplatný identifikátor tajemství.";
            return false;
        }

        error = null;
        return true;
    }

    private SecretToolResult Run(IReadOnlyList<string> args, string? stdin)
    {
        using var cts = new CancellationTokenSource(CommandTimeout);
        try
        {
            return _runner(_executablePath, args, stdin, cts.Token);
        }
        catch (OperationCanceledException)
        {
            return new SecretToolResult(124, string.Empty, "timeout");
        }
        catch (Exception ex)
        {
            return new SecretToolResult(1, string.Empty, ex.Message);
        }
    }

    private static string Describe(SecretToolResult result)
    {
        var detail = string.IsNullOrWhiteSpace(result.StandardError)
            ? $"exit {result.ExitCode}"
            : result.StandardError.Trim();
        return detail.Length > 160 ? detail[..160] : detail;
    }

    private const string UnavailableMessage =
        "Systémové úložiště tajemství není dostupné: příkaz 'secret-tool' (balíček libsecret-tools) " +
        "nebyl nalezen. Nainstalujte libsecret-tools, přihlaste se do uživatelské klíčenky a zkuste to znovu; " +
        "tajemství nebylo uloženo.";

    private static string? FindOnPath(string executable)
    {
        if (Path.IsPathRooted(executable)) return File.Exists(executable) ? executable : null;
        var path = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var directory in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = Path.Combine(directory, executable);
            if (File.Exists(candidate)) return candidate;
        }

        return null;
    }

    private static SecretToolResult DefaultRunner(
        string fileName, IReadOnlyList<string> arguments, string? stdin, CancellationToken cancellationToken)
    {
        var info = new ProcessStartInfo
        {
            FileName = fileName,
            RedirectStandardInput = stdin != null,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var argument in arguments) info.ArgumentList.Add(argument);

        using var process = Process.Start(info) ?? throw new InvalidOperationException("secret-tool nelze spustit.");
        if (stdin != null)
        {
            process.StandardInput.Write(stdin);
            process.StandardInput.Close();
        }

        var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
        if (!process.WaitForExit((int)CommandTimeout.TotalMilliseconds))
        {
            try { process.Kill(entireProcessTree: true); } catch { /* best effort */ }
            throw new OperationCanceledException();
        }

        process.WaitForExit();
        return new SecretToolResult(process.ExitCode, stdoutTask.GetAwaiter().GetResult(),
            stderrTask.GetAwaiter().GetResult());
    }
}
