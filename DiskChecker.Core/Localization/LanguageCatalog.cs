using System.Text.Json;

namespace DiskChecker.Core.Localization;

/// <summary>
/// One language entry from the optional Locales/languages.json metadata file.
/// NativeName is shown in language menus; IsRightToLeft drives RTL layout.
/// </summary>
public sealed record LanguageInfo(string Code, string EnglishName, string NativeName, bool IsRightToLeft)
{
    public string DisplayName => string.IsNullOrWhiteSpace(NativeName) ? Code : NativeName;
}

/// <summary>
/// Discovers locale dictionaries placed in the Locales folder and enriches them with
/// display names/RTL metadata from languages.json. Adding a new dictionary (for example
/// ar.json) is enough to make the language appear in both Avalonia and TUI menus.
/// </summary>
public static class LanguageCatalog
{
    public const string MetadataFileName = "languages.json";
    private const string MetadataBaseName = "languages";
    private const string FallbackLocale = "cs";

    // Used only when languages.json is missing or malformed; the metadata file is authoritative.
    private static readonly HashSet<string> BuiltInRtlCodes = new(StringComparer.OrdinalIgnoreCase)
    {
        "ar", "dv", "fa", "ha", "he", "ks", "ku", "ps", "ur", "yi"
    };

    public static IReadOnlyList<LanguageInfo> DiscoverAvailable(string? localesDirectory)
    {
        if (string.IsNullOrWhiteSpace(localesDirectory) || !Directory.Exists(localesDirectory))
            return Array.Empty<LanguageInfo>();

        string[] files;
        try
        {
            files = Directory.GetFiles(localesDirectory, "*.json");
        }
        catch (IOException)
        {
            return Array.Empty<LanguageInfo>();
        }
        catch (UnauthorizedAccessException)
        {
            return Array.Empty<LanguageInfo>();
        }

        var metadata = LoadMetadata(localesDirectory);
        var byCode = new Dictionary<string, LanguageInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var info in metadata)
            byCode[info.Code] = info;

        var discovered = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string path in files)
        {
            string code = Path.GetFileNameWithoutExtension(path);
            if (string.IsNullOrWhiteSpace(code) ||
                code.Equals(MetadataBaseName, StringComparison.OrdinalIgnoreCase) ||
                !IsValidLocaleCode(code) ||
                !seen.Add(code))
            {
                continue;
            }
            discovered.Add(code);
        }

        var result = new List<LanguageInfo>(discovered.Count);
        // Keep metadata order (the ISO list in languages.json) for languages that exist.
        foreach (var info in metadata)
        {
            if (discovered.Any(code => code.Equals(info.Code, StringComparison.OrdinalIgnoreCase)))
                result.Add(info);
        }
        // Any dictionary without metadata is still offered, using its code as its name.
        foreach (string code in discovered
                     .Where(code => !result.Any(item => item.Code.Equals(code, StringComparison.OrdinalIgnoreCase)))
                     .OrderBy(code => code, StringComparer.OrdinalIgnoreCase))
        {
            result.Add(new LanguageInfo(code, code, code, BuiltInRtlCodes.Contains(code)));
        }

        // Keep Czech first when present, followed by English, then metadata order.
        return result
            .OrderBy(item => item.Code.Equals(FallbackLocale, StringComparison.OrdinalIgnoreCase) ? 0
                : item.Code.Equals("en", StringComparison.OrdinalIgnoreCase) ? 1 : 2)
            .ToArray();
    }

    public static IReadOnlyList<LanguageInfo> LoadMetadata(string? localesDirectory)
    {
        if (string.IsNullOrWhiteSpace(localesDirectory)) return Array.Empty<LanguageInfo>();
        string path = Path.Combine(localesDirectory, MetadataFileName);
        if (!File.Exists(path)) return Array.Empty<LanguageInfo>();

        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            if (document.RootElement.ValueKind != JsonValueKind.Array)
                return Array.Empty<LanguageInfo>();

            var result = new List<LanguageInfo>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var element in document.RootElement.EnumerateArray())
            {
                if (element.ValueKind != JsonValueKind.Object) continue;
                string? code = ReadString(element, "code");
                if (string.IsNullOrWhiteSpace(code) || !IsValidLocaleCode(code) || !seen.Add(code))
                    continue;

                string? english = ReadString(element, "name");
                string? native = ReadString(element, "native");
                bool rtl = ReadRtl(element, "rtl");
                result.Add(new LanguageInfo(
                    code.Trim(),
                    string.IsNullOrWhiteSpace(english) ? code : english.Trim(),
                    string.IsNullOrWhiteSpace(native) ? code : native.Trim(),
                    rtl));
            }
            return result;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return Array.Empty<LanguageInfo>();
        }
    }

    public static LanguageInfo? Find(string? localesDirectory, string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) return null;
        string trimmed = code.Trim();
        var metadata = LoadMetadata(localesDirectory);
        foreach (var info in metadata)
        {
            if (info.Code.Equals(trimmed, StringComparison.OrdinalIgnoreCase))
                return info;
        }
        return new LanguageInfo(trimmed, trimmed, trimmed, BuiltInRtlCodes.Contains(trimmed));
    }

    public static bool IsRightToLeft(string? localesDirectory, string? code) =>
        Find(localesDirectory, code)?.IsRightToLeft ?? false;

    public static string GetNativeName(string? localesDirectory, string? code)
    {
        var info = Find(localesDirectory, code);
        return info?.NativeName ?? code ?? string.Empty;
    }

    private static string? ReadString(JsonElement element, string propertyName)
    {
        if (!element.TryGetProperty(propertyName, out var property)) return null;
        return property.ValueKind == JsonValueKind.String ? property.GetString() : null;
    }

    private static bool ReadRtl(JsonElement element, string propertyName)
    {
        if (!element.TryGetProperty(propertyName, out var property)) return false;
        return property.ValueKind switch
        {
            JsonValueKind.Number => property.TryGetInt32(out int number) && number != 0,
            JsonValueKind.True => true,
            JsonValueKind.String => bool.TryParse(property.GetString(), out bool parsed)
                ? parsed
                : string.Equals(property.GetString(), "1", StringComparison.Ordinal),
            _ => false
        };
    }

    private static bool IsValidLocaleCode(string code)
    {
        if (code.Length is < 2 or > 16) return false;
        foreach (char ch in code)
        {
            if (!char.IsAsciiLetterOrDigit(ch) && ch is not ('-' or '_'))
                return false;
        }
        return true;
    }
}
