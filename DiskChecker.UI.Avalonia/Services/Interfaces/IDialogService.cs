using System.Collections.Generic;
using System.Threading.Tasks;

namespace DiskChecker.UI.Avalonia.Services.Interfaces;

/// <summary>Explicit action for pending test-result recovery; closing the dialog means Ignore.</summary>
public enum RecoveryChoice { Ignore, Delete, Import, Archive }

public interface IDialogService
{
    /// <summary>
    /// Show information message dialog
    /// </summary>
    Task ShowInfoAsync(string title, string message);
    
    /// <summary>
    /// Show generic message dialog (same as Info)
    /// </summary>
    Task ShowMessageAsync(string title, string message);
    
    /// <summary>
    /// Show success message dialog with green icon
    /// </summary>
    Task ShowSuccessAsync(string title, string message);
    
    /// <summary>
    /// Show warning message dialog with yellow icon
    /// </summary>
    Task ShowWarningAsync(string title, string message);
    
    /// <summary>
    /// Show error message dialog with red icon
    /// </summary>
    Task ShowErrorAsync(string title, string message);
    
    /// <summary>
    /// Show alert dialog (same as Warning)
    /// </summary>
    Task ShowAlertAsync(string title, string message);
    
    /// <summary>
    /// Show confirmation dialog with Yes/No or Yes/No/Cancel buttons
    /// </summary>
    Task<bool> ShowConfirmationAsync(string title, string message);
    
    /// <summary>
    /// Show dangerous confirmation dialog for destructive operations
    /// </summary>
    Task<bool> ShowDangerConfirmationAsync(string title, string message);

    /// <summary>
    /// Show input dialog with text box
    /// </summary>
    Task<string?> ShowPromptAsync(string title, string message, string defaultValue = "");

    /// <summary>Choose what to do with the displayed recovery inventory.</summary>
    Task<RecoveryChoice> ShowRecoveryChoiceAsync(string title, string message) =>
        Task.FromResult(RecoveryChoice.Ignore);

    Task<RecoveryChoice> ShowRecoveryArchiveChoiceAsync(string title, string message) =>
        Task.FromResult(RecoveryChoice.Ignore);
    
    /// <summary>
    /// Show input dialog with text box (same as PromptAsync)
    /// </summary>
    Task<string?> ShowInputDialogAsync(string title, string message, string defaultValue = "");

    /// <summary>
    /// Shows a platform folder picker and returns selected local filesystem paths.
    /// </summary>
    Task<IReadOnlyList<string>> PickFoldersAsync(string title, bool allowMultiple = true);

    /// <summary>
    /// Shows a platform file picker and returns selected local filesystem paths.
    /// </summary>
    Task<IReadOnlyList<string>> PickFilesAsync(string title, bool allowMultiple = true);

    /// <summary>
    /// Shows a platform save-file picker and returns the selected local filesystem path.
    /// </summary>
    Task<string?> PickSaveFileAsync(string title, string? suggestedFileName = null);
}