using System.Text;
using DiskChecker.Core.Interfaces;
using DiskChecker.UI.Avalonia.Services.Interfaces;

namespace DiskChecker.UI.Avalonia.Services;

/// <summary>
/// Optional disk preparation offered only after a destructive test and its
/// certificate have been persisted. Never part of the raw testing pass.
/// </summary>
public static class PostTestPartitionPreparation
{
    private static string Loc(string key, string fallback, params object[] args)
    {
        var loc = App.GetService<LocaleService>();
        if (loc != null)
            return loc.Get(key, args);
        return args.Length == 0 ? fallback : string.Format(System.Globalization.CultureInfo.InvariantCulture, fallback, args);
    }

    public static async Task<SanitizationResult?> OfferAsync(
        IDialogService dialogs,
        IDiskSanitizationService sanitizer,
        string devicePath,
        string diskName,
        CancellationToken cancellationToken,
        Func<string, CancellationToken, Task>? verifyTarget = null,
        DiskChecker.Core.Models.SanitizationTargetIdentity? expectedTarget = null)
    {
        // No is the default safe action; a completed test is valid without a filesystem.
        if (!await dialogs.ShowConfirmationAsync(
                Loc("PostTest.PrepareTitle", "Příprava testovaného disku"),
                Loc("PostTest.ConfirmBody", "Test a certifikát jsou uložené. Chcete na disku {0} ({1}) vytvořit nový GPT oddíl a souborový systém?", diskName, devicePath)))
            return null;

        var formats = await sanitizer.GetSupportedFileSystemsAsync(cancellationToken);
        if (formats.Count == 0)
        {
            await dialogs.ShowWarningAsync(Loc("PostTest.FormatUnavailableTitle", "Formátování není dostupné"),
                Loc("PostTest.FormatUnavailableBody", "V této instalaci nejsou dostupné nástroje pro vytvoření podporovaného souborového systému."));
            return new SanitizationResult { ErrorMessage = Loc("PostTest.FormatToolsMissing", "Chybí nástroje pro formátování.") };
        }

        string selected = formats[0];
        if (formats.Count > 1)
        {
            var menu = new StringBuilder(Loc("PostTest.SelectFsPrompt", "Zvolte číslo souborového systému, který tato instalace podporuje:"));
            for (int i = 0; i < formats.Count; i++)
                menu.AppendLine().Append(i + 1).Append(". ").Append(formats[i]);

            var answer = await dialogs.ShowPromptAsync(Loc("PostTest.FsTitle", "Souborový systém"), menu.ToString(), "1");
            if (answer == null)
                return null;

            if (!int.TryParse(answer, out int number) || number < 1 || number > formats.Count)
            {
                await dialogs.ShowWarningAsync(Loc("PostTest.InvalidChoiceTitle", "Neplatná volba"), Loc("PostTest.InvalidChoiceBody", "Vyberte číslo některé z nabízených možností."));
                return null;
            }
            selected = formats[number - 1];
        }

        if (!await dialogs.ShowDangerConfirmationAsync(
                Loc("PostTest.ConfirmFormatTitle", "Potvrzení formátování"),
                Loc("PostTest.ConfirmFormatBody", "Na disku {0}\n{1}\nse vytvoří nový GPT oddíl přes celý disk a naformátuje jako {2} (jméno SCCM).\n\nDosavadní tabulka oddílů a jejich obsah budou zničeny. Pokračovat?", diskName, devicePath, selected)))
            return null;

        cancellationToken.ThrowIfCancellationRequested();
        if (verifyTarget != null)
            await verifyTarget(devicePath, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        return await sanitizer.CreatePartitionWithFileSystemAsync(
            devicePath, selected, "SCCM", cancellationToken: cancellationToken,
            expectedTarget: expectedTarget);
    }
}
