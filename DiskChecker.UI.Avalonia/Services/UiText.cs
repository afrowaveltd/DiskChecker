namespace DiskChecker.UI.Avalonia.Services;

/// <summary>
/// Static-safe localization helper for services, converters, and controls that
/// cannot inherit <see cref="ViewModels.ViewModelBase"/>.
/// Falls back to the supplied Czech text when no Avalonia application/locale
/// service is initialized (e.g. unit tests).
/// </summary>
internal static class UiText
{
    public static string Loc(string key, string fallback, params object[] args)
    {
        var loc = App.GetService<LocaleService>();
        if (loc != null)
            return loc.Get(key, args);
        return args.Length == 0 ? fallback : string.Format(System.Globalization.CultureInfo.InvariantCulture, fallback, args);
    }
}
