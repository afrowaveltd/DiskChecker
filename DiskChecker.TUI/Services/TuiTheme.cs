using Spectre.Console;

namespace DiskChecker.TUI.Services;

/// <summary>
/// Terminal palette mirroring the desktop application's semantic colours.
/// Values resolve through <see cref="TuiThemeManager"/> so dark, light, high-contrast
/// and limited-colour/ASCII terminals keep the same semantic meaning.
/// </summary>
public static class TuiTheme
{
    public static Color Primary => TuiThemeManager.Palette.Primary;
    public static Color Success => TuiThemeManager.Palette.Success;
    public static Color Warning => TuiThemeManager.Palette.Warning;
    public static Color Danger => TuiThemeManager.Palette.Danger;
    public static Color Muted => TuiThemeManager.Palette.Muted;
    public static Color Text => TuiThemeManager.Palette.Text;
    public static Color WriteSeries => TuiThemeManager.Palette.WriteSeries;
    public static Color ReadSeries => TuiThemeManager.Palette.ReadSeries;
    public static Color Accent => TuiThemeManager.Palette.Accent;
    public static Color ChartGuide => TuiThemeManager.Palette.ChartGuide;

    /// <summary>Grade colour bands identical to <c>DiskStatusCardItem.GradeColor</c>.</summary>
    public static Color GradeColor(string? grade)
    {
        if (TuiThemeManager.ColorMode == TuiColorMode.Monochrome)
            return grade is null ? Color.Grey : Color.White;
        if (TuiThemeManager.ColorMode == TuiColorMode.Ansi16 || TuiThemeManager.Current == TuiThemeVariant.HighContrast)
        {
            return grade?.Trim().ToUpperInvariant() switch
            {
                "A" or "B" => Color.Lime,
                "C" => Color.Yellow,
                "D" => Color.Fuchsia,
                "E" or "F" => Color.Red,
                _ => Color.Grey
            };
        }

        return grade?.Trim().ToUpperInvariant() switch
        {
            "A" => Color.FromHex("#27AE60"),
            "B" => Color.FromHex("#2ECC71"),
            "C" => Color.FromHex("#F39C12"),
            "D" => Color.FromHex("#E67E22"),
            "E" => Color.FromHex("#E74C3C"),
            "F" => Color.FromHex("#C0392B"),
            _ => Color.FromHex("#6C757D"),
        };
    }

    /// <summary>Health score colour bands identical to the desktop UI.</summary>
    public static Color HealthScoreColor(double? score)
    {
        if (score is null)
        {
            return TuiThemeManager.ColorMode == TuiColorMode.Monochrome ? Color.Grey : Color.FromHex("#888888");
        }

        if (TuiThemeManager.ColorMode == TuiColorMode.Monochrome)
            return Color.White;
        double s = score.Value;
        if (s >= 90) return Color.FromHex("#27AE60");
        if (s >= 80) return Color.FromHex("#2ECC71");
        if (s >= 70) return Color.FromHex("#F1C40F");
        if (s >= 60) return Color.FromHex("#E67E22");
        if (s >= 50) return Color.FromHex("#E74C3C");
        return Color.FromHex("#C0392B");
    }

    /// <summary>Temperature colour bands identical to the desktop UI.</summary>
    public static Color TemperatureColor(int? celsius)
    {
        if (celsius is null or <= 0)
        {
            return Muted;
        }

        if (TuiThemeManager.ColorMode == TuiColorMode.Monochrome)
            return Color.White;
        return celsius.Value switch
        {
            < 40 => Color.FromHex("#27AE60"),
            < 50 => Color.FromHex("#2ECC71"),
            < 60 => Color.FromHex("#F1C40F"),
            < 70 => Color.FromHex("#E67E22"),
            _ => Color.FromHex("#E74C3C"),
        };
    }

    public static string GradeMarkup(string? grade) =>
        $"[{GradeColor(grade).ToMarkup()}]{Markup.Escape(grade ?? "N/A")}[/]";

    public static string TemperatureMarkup(int? celsius) =>
        celsius is null or <= 0
            ? "[grey]N/A[/]"
            : $"[{TemperatureColor(celsius).ToMarkup()}]{celsius.Value}°C[/]";

    public static string ScoreMarkup(double? score) =>
        score is null
            ? "[grey]N/A[/]"
            : $"[{HealthScoreColor(score).ToMarkup()}]{score.Value:F0}[/]";
}
