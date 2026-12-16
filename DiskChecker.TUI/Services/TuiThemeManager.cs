using Spectre.Console;

namespace DiskChecker.TUI.Services;

/// <summary>Semantic terminal theme variants with an explicit high-contrast palette.</summary>
public enum TuiThemeVariant
{
    Dark,
    Light,
    HighContrast
}

/// <summary>Color capabilities detected from the terminal environment.</summary>
public enum TuiColorMode
{
    TrueColor,
    Ansi256,
    Ansi16,
    Monochrome
}

/// <summary>Semantic color slots shared by every TUI screen.</summary>
public sealed record TuiPalette(
    Color Primary,
    Color Success,
    Color Warning,
    Color Danger,
    Color Muted,
    Color Text,
    Color WriteSeries,
    Color ReadSeries,
    Color Accent,
    Color ChartGuide,
    bool UsesTrueColor);

/// <summary>Glyph set used for icons, bullets and borders (Unicode or safe ASCII fallback).</summary>
public sealed record TuiGlyphs(
    string Disk,
    string Surface,
    string Smart,
    string Seek,
    string Destructive,
    string Safe,
    string Analysis,
    string Report,
    string History,
    string Settings,
    string About,
    string Bullet,
    string Check,
    string Cross,
    string Warning,
    string Arrow,
    bool IsUnicode)
{
    public static readonly TuiGlyphs Unicode = new(
        "💾", "📈", "🔬", "🎯", "⚠", "🛡", "📊", "📄", "📜", "⚙", "ℹ",
        "•", "✓", "✗", "!", "→", true);

    public static readonly TuiGlyphs Ascii = new(
        "[D]", "[S]", "[SM]", "[Q]", "[!]", "[SAFE]", "[A]", "[R]", "[H]", "[*]", "[i]",
        "-", "+", "x", "!", "->", false);
}

/// <summary>
/// Pure theme/capability resolution (testable without touching the process environment)
/// plus the process-wide current theme. Rendering reads only the current palette snapshot.
/// </summary>
public static class TuiThemeEngine
{
    public static TuiThemeVariant ResolveVariant(string? requested, Func<string, string?> getEnv)
    {
        // "auto" (the default persisted preference) follows DISKCHECKER_THEME / Dark.
        var value = requested?.Trim().ToLowerInvariant() switch
        {
            null or "" or "auto" => (getEnv("DISKCHECKER_THEME") ?? string.Empty).Trim().ToLowerInvariant(),
            var explicitValue => explicitValue
        };
        return value switch
        {
            "light" or "svetly" or "světlý" => TuiThemeVariant.Light,
            "contrast" or "high-contrast" or "highcontrast" or "kontrast" => TuiThemeVariant.HighContrast,
            _ => TuiThemeVariant.Dark
        };
    }

    public static TuiColorMode DetectColorMode(Func<string, string?> getEnv, bool outputRedirected)
    {
        var term = (getEnv("TERM") ?? string.Empty).ToLowerInvariant();
        if (!string.IsNullOrEmpty(getEnv("NO_COLOR")) || term == "dumb")
            return TuiColorMode.Monochrome;
        var colorTerm = (getEnv("COLORTERM") ?? string.Empty).ToLowerInvariant();
        if (colorTerm.Contains("truecolor", StringComparison.Ordinal) ||
            colorTerm.Contains("24bit", StringComparison.Ordinal))
            return TuiColorMode.TrueColor;
        if (term.Contains("256color", StringComparison.Ordinal) || outputRedirected)
            return outputRedirected && !term.Contains("256color", StringComparison.Ordinal)
                ? TuiColorMode.Ansi16
                : TuiColorMode.Ansi256;
        return TuiColorMode.Ansi16;
    }

    public static bool DetectUnicodeSupport(Func<string, string?> getEnv)
    {
        if (getEnv("DISKCHECKER_ASCII") is "1" or "true" or "yes") return false;
        if (getEnv("NO_UNICODE") is "1" or "true") return false;
        var term = (getEnv("TERM") ?? string.Empty).ToLowerInvariant();
        if (term == "dumb" || term.StartsWith("linux", StringComparison.Ordinal)) return false;
        var lc = (getEnv("LC_ALL") ?? getEnv("LC_CTYPE") ?? getEnv("LANG") ?? string.Empty).ToUpperInvariant();
        if (lc.Contains("UTF-8", StringComparison.Ordinal) || lc.Contains("UTF8", StringComparison.Ordinal))
            return true;
        // Windows Terminal / ssh clients generally use UTF-8 even when LANG is inherited.
        return getEnv("WT_SESSION") != null || getEnv("SSH_TTY") != null;
    }

    public static TuiPalette ResolvePalette(TuiThemeVariant variant, TuiColorMode mode)
    {
        if (mode == TuiColorMode.Monochrome)
        {
            return new TuiPalette(Color.Grey, Color.White, Color.White, Color.White,
                Color.Grey, Color.White, Color.White, Color.White, Color.White, Color.Grey, false);
        }

        if (mode == TuiColorMode.Ansi16 || variant == TuiThemeVariant.HighContrast)
        {
            var highContrast = variant == TuiThemeVariant.HighContrast;
            return new TuiPalette(
                highContrast ? Color.Aqua : Color.Blue,
                highContrast ? Color.Lime : Color.Green,
                highContrast ? Color.Yellow : Color.Yellow,
                highContrast ? Color.Red : Color.Red,
                highContrast ? Color.Silver : Color.Grey,
                highContrast ? Color.White : Color.White,
                highContrast ? Color.Fuchsia : Color.Red,
                highContrast ? Color.Lime : Color.Green,
                highContrast ? Color.Yellow : Color.Aqua,
                highContrast ? Color.Grey : Color.Grey,
                false);
        }

        return variant == TuiThemeVariant.Light
            ? new TuiPalette(
                Color.FromHex("#0969DA"), Color.FromHex("#1A7F37"), Color.FromHex("#9A6700"),
                Color.FromHex("#CF222E"), Color.FromHex("#57606A"), Color.FromHex("#1F2328"),
                Color.FromHex("#CF222E"), Color.FromHex("#1A7F37"), Color.FromHex("#8250DF"),
                Color.FromHex("#8C959F"), true)
            : new TuiPalette(
                Color.FromHex("#58A6FF"), Color.FromHex("#3FB950"), Color.FromHex("#D29922"),
                Color.FromHex("#F85149"), Color.FromHex("#8B949E"), Color.FromHex("#F0F6FC"),
                Color.FromHex("#EF4444"), Color.FromHex("#22C55E"), Color.FromHex("#BC8CFF"),
                Color.FromHex("#4B5563"), true);
    }
}

/// <summary>Mutable current TUI theme selected at startup or by the user at runtime.</summary>
public static class TuiThemeManager
{
    private static TuiThemeVariant _variant = TuiThemeEngine.ResolveVariant(null, Environment.GetEnvironmentVariable);
    private static TuiColorMode _colorMode = TuiThemeEngine.DetectColorMode(Environment.GetEnvironmentVariable, Console.IsOutputRedirected);
    private static bool _unicode = TuiThemeEngine.DetectUnicodeSupport(Environment.GetEnvironmentVariable);

    public static TuiThemeVariant Current => _variant;
    public static TuiColorMode ColorMode => _colorMode;
    public static TuiPalette Palette => TuiThemeEngine.ResolvePalette(_variant, _colorMode);
    public static TuiGlyphs Glyphs => _unicode ? TuiGlyphs.Unicode : TuiGlyphs.Ascii;
    public static bool SupportsUnicode => _unicode;

    public static void SetVariant(TuiThemeVariant variant) => _variant = variant;

    internal static void ApplyForTests(TuiThemeVariant variant, TuiColorMode colorMode, bool unicode)
    {
        _variant = variant;
        _colorMode = colorMode;
        _unicode = unicode;
    }

    internal static void ResetFromEnvironment()
    {
        _variant = TuiThemeEngine.ResolveVariant(null, Environment.GetEnvironmentVariable);
        _colorMode = TuiThemeEngine.DetectColorMode(Environment.GetEnvironmentVariable, Console.IsOutputRedirected);
        _unicode = TuiThemeEngine.DetectUnicodeSupport(Environment.GetEnvironmentVariable);
    }
}
