using DiskChecker.Core.Interfaces;
using DiskChecker.Core.Services;

namespace DiskChecker.TUI.Services;

/// <summary>
/// Formats classified disk I/O failures with localized actionable advice so the
/// terminal front end can tell a disconnected disk from a USB bridge/cable,
/// permission or busy-device problem.
/// </summary>
public static class TuiDiskFailureText
{
    /// <summary>Returns localized advice for a diagnosis key, or null when unavailable.</summary>
    public static string? Advice(TuiContext context, string? adviceKey)
    {
        if (string.IsNullOrWhiteSpace(adviceKey))
        {
            return null;
        }

        string text = context.L(adviceKey);
        return string.IsNullOrWhiteSpace(text) || string.Equals(text, adviceKey, StringComparison.Ordinal)
            ? null
            : text;
    }

    /// <summary>Appends localized advice to a message when the advice key is known.</summary>
    public static string AppendAdvice(TuiContext context, string message, string? adviceKey)
    {
        string? advice = Advice(context, adviceKey);
        if (advice is null)
        {
            return message;
        }

        return string.IsNullOrWhiteSpace(message) ? advice : message + " — " + advice;
    }

    /// <summary>Describes an exception through PowerSessionGuard and appends failure advice.</summary>
    public static string DescribeException(TuiContext context, Exception exception, bool isUsb)
    {
        var diagnosis = DiskFailureClassifier.Classify(exception, isUsb);
        return AppendAdvice(
            context,
            PowerSessionGuard.Describe(exception),
            diagnosis.AdviceKey);
    }

    /// <summary>
    /// Diagnoses a failed sanitization result from its error details, preferring device
    /// disappearance and USB communication codes over generic follow-up errors.
    /// </summary>
    public static DiskFailureDiagnosis? DiagnoseSanitization(SanitizationResult? result, bool isUsb)
    {
        if (result is null)
        {
            return null;
        }

        var detail = result.ErrorDetails.FirstOrDefault(error =>
                error.ErrorCode is DiskFailureClassifier.CodeDeviceDisappeared
                    or "USB_COMM_RETRY" or "USB_TRANSITION_RECOVERY" or "NON_ZERO_DATA"
                    or "ZERO_BYTE_READ" or "ZERO_BYTES_READ" or "PARTIAL_READ" or "PARTIAL_WRITE")
            ?? result.ErrorDetails.LastOrDefault();

        DiskFailureDiagnosis diagnosis = detail is null
            ? DiskFailureClassifier.ClassifyFailure(null, result.ErrorMessage, isUsb)
            : DiskFailureClassifier.ClassifyFailure(detail.ErrorCode, detail.Message ?? result.ErrorMessage, isUsb);

        if (diagnosis.Kind == DiskFailureKind.Unknown && !string.IsNullOrWhiteSpace(result.ErrorMessage))
        {
            diagnosis = DiskFailureClassifier.ClassifyFailure(null, result.ErrorMessage, isUsb);
        }

        return diagnosis;
    }
}
