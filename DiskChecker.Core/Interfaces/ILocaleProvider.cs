using DiskChecker.Core.Localization;

namespace DiskChecker.Core.Interfaces;

/// <summary>
/// Provides localized strings for the application.
/// Implemented by the UI layer's LocaleService.
/// </summary>
public interface ILocaleProvider
{
    /// <summary>
    /// Gets a localized string by key.
    /// </summary>
    string GetString(string key);
    
    /// <summary>
    /// Gets a localized string by key with fallback.
    /// </summary>
    string GetString(string key, string fallback);

    /// <summary>
    /// Gets a localized string for an explicit locale when the provider supports it.
    /// Default providers fall back to the currently selected locale.
    /// </summary>
    string GetString(string locale, string key, string fallback) => GetString(key, fallback);

    /// <summary>
    /// Languages discovered from the Locales folder (dictionary files enriched by
    /// languages.json). Providers that do not support discovery return an empty list.
    /// </summary>
    IReadOnlyList<LanguageInfo> GetAvailableLanguages() => Array.Empty<LanguageInfo>();

    /// <summary>True when the currently active locale uses right-to-left layout.</summary>
    bool IsRightToLeft => false;
}
