using DiskChecker.Core.Localization;

namespace DiskChecker.UI.Avalonia.ViewModels;

/// <summary>Language menu entry showing the native language name and RTL metadata.</summary>
public class LanguageItem
{
    public string Code { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string Flag { get; init; } = string.Empty;
    public bool IsRightToLeft { get; init; }

    /// <summary>Native name with a visible RTL marker for right-to-left languages.</summary>
    public string DisplayName => IsRightToLeft ? $"{Name} (RTL)" : Name;

    public override string ToString() => DisplayName;

    public static LanguageItem From(LanguageInfo info) => new()
    {
        Code = info.Code,
        Name = string.IsNullOrWhiteSpace(info.NativeName) ? info.Code : info.NativeName,
        Flag = FlagFor(info.Code),
        IsRightToLeft = info.IsRightToLeft
    };

    public static string FlagFor(string? code) => code?.ToLowerInvariant() switch
    {
        "cs" => "🇨🇿",
        "en" => "🇬🇧",
        "de" => "🇩🇪",
        "ar" => "🇸🇦",
        _ => "🌐"
    };
}
