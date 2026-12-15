using System.Diagnostics;

namespace DiskChecker.Application.Services;

internal delegate Task<string?> SystemCommandRunnerAsync(
    string fileName, IReadOnlyList<string> arguments, CancellationToken cancellationToken);

/// <summary>Runs a short-lived inspection command with ArgumentList, concurrent pipe reads and a timeout.</summary>
internal static class SystemCommandRunner
{
    private static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(30);

    internal static async Task<string?> RunAsync(
        string fileName, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = fileName,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            foreach (var argument in arguments)
            {
                psi.ArgumentList.Add(argument);
            }

            using var process = Process.Start(psi);
            if (process == null)
            {
                return null;
            }

            var outputTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var errorTask = process.StandardError.ReadToEndAsync(cancellationToken);

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(CommandTimeout);

            try
            {
                await process.WaitForExitAsync(cts.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch
                {
                    // Ignore errors killing the process.
                }

                Debug.WriteLine($"[SystemCommandRunner] Command timed out: {fileName} {string.Join(' ', arguments)}");
                return null;
            }

            await errorTask;
            if (process.ExitCode != 0)
            {
                return null;
            }

            return await outputTask;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return null;
        }
        catch
        {
            return null;
        }
    }
}
