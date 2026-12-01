using System;

namespace DiskChecker.Core.Models;

public enum ChartLinePattern { Solid, Dashed, Dotted }

public sealed record ChartLineStyle(string Color, double Width, ChartLinePattern Pattern)
{
    public bool IsValid => Color is { Length: 7 } && Color[0] == '#' &&
        Uri.IsHexDigit(Color[1]) && Uri.IsHexDigit(Color[2]) && Uri.IsHexDigit(Color[3]) &&
        Uri.IsHexDigit(Color[4]) && Uri.IsHexDigit(Color[5]) && Uri.IsHexDigit(Color[6]) &&
        double.IsFinite(Width) && Width >= 1 && Width <= 8 && Enum.IsDefined(Pattern);
}

/// <summary>Presentation only; never used by scoring or raw I/O.</summary>
public sealed record ChartAppearanceSettings(
    ChartLineStyle ActiveWrite, ChartLineStyle PreviousWrite,
    ChartLineStyle ActiveRead, ChartLineStyle PreviousRead, ChartLineStyle Seek)
{
    public static ChartAppearanceSettings Default { get; } = new(
        new("#FF5A5A", 3, ChartLinePattern.Solid),
        new("#8A3A3A", 1.5, ChartLinePattern.Dashed),
        new("#45D97B", 3, ChartLinePattern.Solid),
        new("#2F6B47", 1.5, ChartLinePattern.Dashed),
        new("#329BEB", 2, ChartLinePattern.Solid));

    public bool IsValid => ActiveWrite?.IsValid == true && PreviousWrite?.IsValid == true &&
        ActiveRead?.IsValid == true && PreviousRead?.IsValid == true && Seek?.IsValid == true;

    public ChartLineStyle ForSanitization(bool write, bool active) =>
        write ? (active ? ActiveWrite : PreviousWrite) : (active ? ActiveRead : PreviousRead);

    public static ChartAppearanceSettings Normalize(ChartAppearanceSettings? value) =>
        value?.IsValid == true ? value : Default;
}
