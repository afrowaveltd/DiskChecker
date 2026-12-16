using System.Text.Json;
using DiskChecker.Core.Interfaces;
using DiskChecker.Core.Localization;

namespace DiskChecker.TUI.Services;

/// <summary>
/// Flat JSON locale provider shared with the desktop application. It reads the
/// exact same \`Locales/*.json\` files so both front ends use one vocabulary.
/// Missing keys fall back to Czech and finally to a visible [[key]] marker.
/// </summary>
public sealed class TuiLocaleService : ILocaleProvider
{
    private const string FallbackLocale = "cs";
    private readonly Dictionary<string, string> _current = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _fallback = new(StringComparer.OrdinalIgnoreCase);
    private readonly string _localesDirectory;
    private string _currentLocale = FallbackLocale;

    public TuiLocaleService(string? localesDirectory = null)
    {
        _localesDirectory = localesDirectory ?? Path.Combine(AppContext.BaseDirectory, "Locales");
        LoadLocale(FallbackLocale, _fallback);
        foreach (var pair in _fallback)
        {
            _current[pair.Key] = pair.Value;
        }
    }

    public event EventHandler? LocaleChanged;

    public string CurrentLocale => _currentLocale;

    public int KeyCount => _current.Count;

    /// <summary>True when the active locale uses right-to-left script.</summary>
    public bool IsRightToLeft => LanguageCatalog.IsRightToLeft(_localesDirectory, _currentLocale);

    /// <summary>Discovered dictionaries with native names and RTL flags from languages.json.</summary>
    public IReadOnlyList<LanguageInfo> AvailableLanguages => LanguageCatalog.DiscoverAvailable(_localesDirectory);

    /// <summary>Locale codes available on disk (excludes languages.json metadata).</summary>
    public IReadOnlyList<string> AvailableLocales
    {
        get
        {
            var codes = AvailableLanguages.Select(language => language.Code).ToArray();
            return codes.Length > 0 ? codes : new[] { FallbackLocale };
        }
    }

    /// <summary>Metadata for a locale code (native name and RTL flag).</summary>
    public LanguageInfo GetLanguageInfo(string? code) =>
        LanguageCatalog.Find(_localesDirectory, code) ?? new LanguageInfo(code ?? string.Empty, code ?? string.Empty, code ?? string.Empty, false);

    /// <summary>Native language name with an explicit RTL marker when applicable.</summary>
    public string GetLanguageDisplayName(string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) return string.Empty;
        var info = GetLanguageInfo(code);
        return info.IsRightToLeft ? $"{info.DisplayName} (RTL)" : info.DisplayName;
    }

    public void SetLocale(string locale)
    {
        if (string.IsNullOrWhiteSpace(locale))
        {
            return;
        }

        _current.Clear();
        LoadLocale(locale, _current);
        if (_current.Count == 0)
        {
            LoadLocale(FallbackLocale, _current);
            locale = FallbackLocale;
        }

        _currentLocale = locale;
        LocaleChanged?.Invoke(this, EventArgs.Empty);
    }

    public string Get(string key) => GetString(key);

    public string Get(string key, params object[] args)
    {
        string template = GetString(key);
        try
        {
            return string.Format(System.Globalization.CultureInfo.CurrentCulture, template, args);
        }
        catch (FormatException)
        {
            return template;
        }
    }

    public string GetString(string key)
    {
        if (string.IsNullOrEmpty(key))
        {
            return string.Empty;
        }

        if (_current.TryGetValue(key, out string? value))
        {
            return value;
        }

        return _fallback.TryGetValue(key, out string? fallback) ? fallback : $"[[{key}]]";
    }

    public string GetString(string key, string fallback) =>
        _current.TryGetValue(key, out string? value)
            ? value
            : _fallback.TryGetValue(key, out string? fallbackValue)
                ? fallbackValue
                : fallback;

    private readonly Dictionary<string, Dictionary<string, string>> _localeCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Gets a localized string for an explicit locale without changing the active UI locale.
    /// </summary>
    public string GetString(string locale, string key, string fallback)
    {
        if (string.IsNullOrWhiteSpace(locale) || locale.Equals("follow", StringComparison.OrdinalIgnoreCase) ||
            locale.Equals(_currentLocale, StringComparison.OrdinalIgnoreCase))
        {
            return GetString(key, fallback);
        }

        Dictionary<string, string> catalog;
        lock (_localeCache)
        {
            if (!_localeCache.TryGetValue(locale, out catalog!))
            {
                catalog = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                LoadLocale(locale, catalog);
                _localeCache[locale] = catalog;
            }
        }

        if (catalog.TryGetValue(key, out string? value))
            return value;
        return _fallback.TryGetValue(key, out string? fb) ? fb : fallback;
    }

    private void LoadLocale(string locale, Dictionary<string, string> target)
    {
        try
        {
            string path = Path.Combine(_localesDirectory, locale + ".json");
            if (!File.Exists(path))
            {
                return;
            }

            var dictionary = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path));
            if (dictionary is null)
            {
                return;
            }

            foreach (var pair in dictionary)
            {
                target[pair.Key] = pair.Value;
            }
        }
        catch (IOException)
        {
            // Missing or unreadable locale files degrade to the Czech fallback.
        }
        catch (JsonException)
        {
            // Malformed locale files degrade to the Czech fallback.
        }
    }
}
