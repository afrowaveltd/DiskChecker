using System.Text;
using DiskChecker.Core.Interfaces;

namespace DiskChecker.TUI.Services;

/// <summary>
/// Prompt callbacks for the post-test partition offer. Classic screens use the Spectre
/// console defaults; native Terminal.Gui screens pass native dialogs and file-system picker
/// so the prompt never fights the active Terminal.Gui driver.
/// </summary>
internal sealed record TuiPartitionPrompts(
    Func<string, string, bool, bool> Confirm,
    Action<string, string> Warning,
    Func<string, string?, string?> Ask,
    Func<IReadOnlyList<string>, string?>? SelectFileSystem = null);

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
        Func<string, CancellationToken, Task>? verifyTarget = null,
        TuiPartitionPrompts? prompts = null)
    {
        prompts ??= new TuiPartitionPrompts(
            (title, message, danger) => context.Dialogs.Confirm(title, message, danger),
            (title, message) => context.Dialogs.Warning(title, message),
            (question, defaultValue) => context.Dialogs.Ask(question, defaultValue));

        if (!prompts.Confirm(
                context.L("PostTest.PrepareTitle"),
                context.L("PostTest.ConfirmBody", diskName, devicePath),
                false))
            return null;

        var formats = await sanitizer.GetSupportedFileSystemsAsync(cancellationToken);
        if (formats.Count == 0)
        {
            prompts.Warning(context.L("PostTest.FormatUnavailableTitle"), context.L("PostTest.FormatUnavailableBody"));
            return new SanitizationResult { ErrorMessage = context.L("PostTest.FormatToolsMissing") };
        }

        string selected = formats[0];
        if (formats.Count > 1)
        {
            if (prompts.SelectFileSystem != null)
            {
                var picked = prompts.SelectFileSystem(formats);
                if (picked == null)
                    return null;
                selected = formats.FirstOrDefault(format =>
                    string.Equals(format, picked, StringComparison.OrdinalIgnoreCase)) ?? string.Empty;
                if (selected.Length == 0)
                {
                    prompts.Warning(context.L("PostTest.InvalidChoiceTitle"), context.L("PostTest.InvalidChoiceBody"));
                    return null;
                }
            }
            else
            {
                var menu = new StringBuilder(context.L("PostTest.SelectFsPrompt"));
                for (int i = 0; i < formats.Count; i++)
                    menu.Append('\n').Append(i + 1).Append(". ").Append(formats[i]);

                var answer = prompts.Ask(menu.ToString(), "1");
                if (answer == null)
                    return null;
                if (!int.TryParse(answer, out int number) || number < 1 || number > formats.Count)
                {
                    prompts.Warning(context.L("PostTest.InvalidChoiceTitle"), context.L("PostTest.InvalidChoiceBody"));
                    return null;
                }
                selected = formats[number - 1];
            }
        }

        if (!prompts.Confirm(
                context.L("PostTest.ConfirmFormatTitle"),
                context.L("PostTest.ConfirmFormatBody", diskName, devicePath, selected),
                true))
            return null;

        cancellationToken.ThrowIfCancellationRequested();
        if (verifyTarget != null)
            await verifyTarget(devicePath, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return await sanitizer.CreatePartitionWithFileSystemAsync(
            devicePath, selected, "SCCM", cancellationToken: cancellationToken,
            expectedTarget: expectedTarget).ConfigureAwait(false);
    }
}
