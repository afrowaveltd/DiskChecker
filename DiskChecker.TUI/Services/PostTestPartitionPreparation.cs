using System.Text;
using DiskChecker.Core.Interfaces;

namespace DiskChecker.TUI.Services;

/// <summary>Interactive, explicitly confirmed GPT preparation after persisted testing.</summary>
internal static class PostTestPartitionPreparation
{
    public static async Task<SanitizationResult?> OfferAsync(
        TuiContext context,
        IDiskSanitizationService sanitizer,
        string devicePath,
        string diskName,
        CancellationToken cancellationToken,
        DiskChecker.Core.Models.SanitizationTargetIdentity? expectedTarget = null,
        Func<string, CancellationToken, Task>? verifyTarget = null)
    {
        if (!context.Dialogs.Confirm(
                context.L("PostTest.PrepareTitle"),
                context.L("PostTest.ConfirmBody", diskName, devicePath),
                danger: false))
            return null;

        var formats = await sanitizer.GetSupportedFileSystemsAsync(cancellationToken);
        if (formats.Count == 0)
        {
            context.Dialogs.Warning(context.L("PostTest.FormatUnavailableTitle"), context.L("PostTest.FormatUnavailableBody"));
            return new SanitizationResult { ErrorMessage = context.L("PostTest.FormatToolsMissing") };
        }

        string selected = formats[0];
        if (formats.Count > 1)
        {
            var menu = new StringBuilder(context.L("PostTest.SelectFsPrompt"));
            for (int i = 0; i < formats.Count; i++)
                menu.Append('\n').Append(i + 1).Append(". ").Append(formats[i]);

            var answer = context.Dialogs.Ask(menu.ToString(), "1");
            if (answer == null)
                return null;
            if (!int.TryParse(answer, out int number) || number < 1 || number > formats.Count)
            {
                context.Dialogs.Warning(context.L("PostTest.InvalidChoiceTitle"), context.L("PostTest.InvalidChoiceBody"));
                return null;
            }
            selected = formats[number - 1];
        }

        if (!context.Dialogs.Confirm(
                context.L("PostTest.ConfirmFormatTitle"),
                context.L("PostTest.ConfirmFormatBody", diskName, devicePath, selected),
                danger: true))
            return null;

        cancellationToken.ThrowIfCancellationRequested();
        if (verifyTarget != null)
            await verifyTarget(devicePath, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return await sanitizer.CreatePartitionWithFileSystemAsync(
            devicePath, selected, "SCCM", cancellationToken: cancellationToken,
            expectedTarget: expectedTarget);
    }
}
