using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Avalonia.Controls;
using DiskChecker.Core.Interfaces;
using DiskChecker.Core.Localization;

namespace DiskChecker.UI.Avalonia.Services;

/// <summary>
/// Flat JSON dictionary localization service.
/// Loads locale files from the Locales folder (e.g. cs.json, en.json).
/// Falls back to Czech if a key is missing in the current locale.
/// Implements INotifyPropertyChanged so XAML bindings refresh on locale change.
/// </summary>
public class LocaleService : ILocaleProvider, INotifyPropertyChanged
{
    private const string LocalesFolder = "Locales";
    private const string FallbackLocale = "cs";
    private readonly string _localesDirectory;

    private volatile Dictionary<string, string> _current = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _fallback = new(StringComparer.OrdinalIgnoreCase);
    private string _currentLocale = FallbackLocale;
    private int _generation; // incremented on each locale change to trigger binding refresh

    public string CurrentLocale => _currentLocale;
    public int Generation => _generation;
    public bool IsRightToLeft => LanguageCatalog.IsRightToLeft(_localesDirectory, _currentLocale);

    public event Action? LocaleChanged;
    public event PropertyChangedEventHandler? PropertyChanged;

    public LocaleService(string? localesDirectory = null)
    {
        _localesDirectory = localesDirectory ?? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, LocalesFolder);
        LoadLocale(FallbackLocale, _fallback);
        _currentLocale = FallbackLocale;
        // Copy fallback to current initially
        foreach (var kv in _fallback)
            _current[kv.Key] = kv.Value;
    }

    /// <summary>
    /// Get a localized string by key. Falls back to Czech if missing.
    /// </summary>
    public string Get(string key)
    {
        if (_current.TryGetValue(key, out var value))
            return value;
        if (_fallback.TryGetValue(key, out var fb))
            return fb;
        return $"[[{key}]]";
    }

    /// <summary>
    /// Get a localized string with formatting arguments.
    /// </summary>
    public string Get(string key, params object[] args)
    {
        var template = Get(key);
        if (args == null || args.Length == 0) return template;

        // Legacy locale templates use the named placeholder "{ex.Message}"; normalize it
        // to a positional placeholder so the actual detail is shown instead of the raw token.
        var normalized = template.Replace("{ex.Message}", "{0}");
        try { return string.Format(normalized, args); }
        catch (FormatException) { return template; }
    }

    /// <summary>
    /// Indexer for XAML binding: {Binding L[KeyName]}
    /// </summary>
    public string this[string key] => Get(key);

    public string GetString(string key)
    {
        return Get(key);
    }

    public string GetString(string key, string fallback)
    {
        return _current.TryGetValue(key, out var value)
            ? value
            : _fallback.TryGetValue(key, out var fb)
                ? fb
                : fallback;
    }

    private readonly Dictionary<string, Dictionary<string, string>> _localeCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Gets a localized string for an explicit locale (for example a report or email
    /// language) without changing the currently selected UI locale.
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

        if (catalog.TryGetValue(key, out var value))
            return value;
        return _fallback.TryGetValue(key, out var fb) ? fb : fallback;
    }

    /// <summary>
    /// Switch to a different locale. Loads the JSON file and merges with fallback.
    /// </summary>
    public void SetLocale(string locale)
    {
        // Publish a complete snapshot; background test callbacks may read translations concurrently.
        var next = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        LoadLocale(locale, next);
        _current = next;
        _currentLocale = locale;
        _generation++;
        LocaleChanged?.Invoke();
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Generation)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsRightToLeft)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item"));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
    }

    /// <summary>
    /// Get all available locale codes by scanning Locales/*.json (languages.json is metadata,
    /// not a locale dictionary).
    /// </summary>
    public IReadOnlyList<string> GetAvailableLocales() =>
        GetAvailableLanguages().Select(language => language.Code).ToList();

    /// <summary>
    /// Discover available dictionaries and their native names/RTL flags from languages.json.
    /// Adding ar.json (or any other dictionary) is enough to expose that language in menus.
    /// </summary>
    public IReadOnlyList<LanguageInfo> GetAvailableLanguages() =>
        LanguageCatalog.DiscoverAvailable(_localesDirectory);

    /// <summary>Applies the active locale's RTL/LTR flow direction to a window or dialog.</summary>
    public void ApplyFlowDirection(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);
        window.FlowDirection = IsRightToLeft
            ? global::Avalonia.Media.FlowDirection.RightToLeft
            : global::Avalonia.Media.FlowDirection.LeftToRight;
    }

    /// <summary>Metadata for one locale code (native name and RTL flag).</summary>
    public LanguageInfo GetLanguageInfo(string? code) =>
        LanguageCatalog.Find(_localesDirectory, code) ?? new LanguageInfo(code ?? string.Empty, code ?? string.Empty, code ?? string.Empty, false);

    /// <summary>Native language name used by language menus.</summary>
    public string GetLanguageDisplayName(string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) return string.Empty;
        var info = GetLanguageInfo(code);
        return info.IsRightToLeft ? $"{info.DisplayName} (RTL)" : info.DisplayName;
    }

    private void LoadLocale(string locale, Dictionary<string, string> target)
    {
        try
        {
            var path = Path.Combine(_localesDirectory, $"{locale}.json");
            if (!File.Exists(path))
                return;

            var json = File.ReadAllText(path);
            var dict = JsonSerializer.Deserialize<Dictionary<string, string>>(json);
            if (dict != null)
            {
                foreach (var kv in dict)
                    target[kv.Key] = kv.Value;
            }
        }
        catch { /* ignore load errors, fallback will handle */ }
    }
}
