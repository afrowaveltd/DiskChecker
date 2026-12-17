using System.Text.RegularExpressions;

namespace DiskChecker.Application.Services;

/// <summary>
/// Resolves the original user's home directory from SUDO_USER without invoking a shell.
/// Only a strict Linux user-name pattern is accepted; /etc/passwd is parsed in-process
/// and a safe conventional fallback is used when the account has no entry.
/// </summary>
internal static class SudoHomeResolver
{
    private static readonly Regex ValidUserRegex = new(
        @"^[A-Za-z0-9_][A-Za-z0-9._-]{0,63}$",
        RegexOptions.CultureInvariant);

    internal static string? Resolve(string? sudoUser, string? passwdContent)
    {
        if (string.IsNullOrWhiteSpace(sudoUser) || !ValidUserRegex.IsMatch(sudoUser) ||
            string.Equals(sudoUser, "root", StringComparison.Ordinal))
        {
            return null;
        }

        if (!string.IsNullOrWhiteSpace(passwdContent))
        {
            foreach (var rawLine in passwdContent.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var fields = rawLine.TrimEnd('\r').Split(':');
                if (fields.Length < 7 || !string.Equals(fields[0], sudoUser, StringComparison.Ordinal))
                {
                    continue;
                }

                var home = fields[5];
                return IsSafeAbsoluteHome(home) ? home.TrimEnd('/') is { Length: > 0 } trimmed ? trimmed : home : null;
            }
        }

        return $"/home/{sudoUser}";
    }

    private static bool IsSafeAbsoluteHome(string? home)
    {
        if (string.IsNullOrWhiteSpace(home) || !home.StartsWith('/'))
        {
            return false;
        }

        if (home.Contains('\0') || home.Contains('\n') || home.Contains('\r'))
        {
            return false;
        }

        foreach (var segment in home.Split('/'))
        {
            if (segment == "..")
            {
                return false;
            }
        }

        return true;
    }
}
