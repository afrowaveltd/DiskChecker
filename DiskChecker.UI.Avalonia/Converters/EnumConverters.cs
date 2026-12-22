using System;
using System.Globalization;
using Avalonia.Data.Converters;
using DiskChecker.UI.Avalonia.Services;

namespace DiskChecker.UI.Avalonia.Converters;

/// <summary>
/// Returns true when the bound enum value equals the ConverterParameter string.
/// Usage: {Binding Phase, Converter={StaticResource EnumEqConverter}, ConverterParameter=Idle}
/// </summary>
public class EnumEqConverter : IValueConverter
{
    public static readonly EnumEqConverter Instance = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is Enum enumValue && parameter is string paramStr)
        {
            return enumValue.ToString().Equals(paramStr, StringComparison.OrdinalIgnoreCase);
        }
        return false;
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>
/// Returns true when the bound enum value does NOT equal the ConverterParameter string.
/// Usage: {Binding Phase, Converter={StaticResource EnumNeqConverter}, ConverterParameter=Idle}
/// </summary>
public class EnumNeqConverter : IValueConverter
{
    public static readonly EnumNeqConverter Instance = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is Enum enumValue && parameter is string paramStr)
        {
            return !enumValue.ToString().Equals(paramStr, StringComparison.OrdinalIgnoreCase);
        }
        return true;
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>
/// Returns true when the bound enum value is one of the comma-separated values in ConverterParameter.
/// Usage: {Binding Phase, Converter={StaticResource EnumInConverter}, ConverterParameter=Running,Verifying}
/// </summary>
public class EnumInConverter : IValueConverter
{
    public static readonly EnumInConverter Instance = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is Enum enumValue && parameter is string paramStr)
        {
            var parts = paramStr.Split(',', StringSplitOptions.TrimEntries);
            foreach (var part in parts)
            {
                if (enumValue.ToString().Equals(part, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }
        return false;
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>
/// Converts an enum value to a human-readable display string.
/// Usage: {Binding Phase, Converter={StaticResource EnumDisplayConverter}}
/// </summary>
public class EnumDisplayConverter : IValueConverter
{
    public static readonly EnumDisplayConverter Instance = new();

    private static string Loc(string key, string fallback) =>
        App.GetService<LocaleService>()?.GetString(key, fallback) ?? fallback;

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is Enum enumValue)
        {
            return enumValue.ToString() switch
            {
                "Idle" => Loc("Enum.Phase.Idle", "Nečinný"),
                "Scanning" => Loc("Enum.Phase.Scanning", "Skenování"),
                "Ready" => Loc("Enum.Phase.Ready", "Připraven"),
                "Running" => Loc("Enum.Phase.Running", "Probíhá"),
                "Verifying" => Loc("Enum.Phase.Verifying", "Ověřování"),
                "Completed" => Loc("Enum.Phase.Completed", "Dokončeno"),
                "Failed" => Loc("Enum.Phase.Failed", "Selhalo"),
                "Cancelled" => Loc("Enum.Phase.Cancelled", "Přerušeno"),
                "Calculating" => Loc("Enum.Phase.Calculating", "Kalkulace"),
                _ => enumValue.ToString()
            };
        }
        return value?.ToString() ?? "";
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
