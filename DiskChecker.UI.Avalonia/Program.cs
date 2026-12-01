using System;
using System.Runtime.InteropServices;
using Avalonia;
using DiskChecker.Core.Services;

namespace DiskChecker.UI.Avalonia;

class Program
{
    [DllImport("libc", EntryPoint = "geteuid")]
    private static extern uint GetEffectiveUserId();

    [STAThread]
    public static void Main(string[] args)
    {
        // Windows uses app.manifest requireAdministrator; Linux must also reject
        // direct non-root launches (desktop entry elevates through polkit).
        if (OperatingSystem.IsLinux() && GetEffectiveUserId() != 0)
        {
            Console.Error.WriteLine("DiskChecker requires root for raw disk access. Run it with sudo or the privileged desktop launcher.");
            Environment.ExitCode = 1;
            return;
        }

        SingleInstanceGuard? instance;
        try { instance = SingleInstanceGuard.TryAcquire(); }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.IO.IOException or System.Threading.WaitHandleCannotBeOpenedException)
        {
            ShowStartupNotice("DiskChecker cannot acquire its machine-wide lock. / Nelze získat zámek aplikace.\n" + ex.Message);
            Environment.ExitCode = 1;
            return;
        }

        using (instance)
        {
            if (instance == null)
            {
                ShowStartupNotice("DiskChecker is already running.\nDiskChecker je již spuštěn.");
                Environment.ExitCode = 1;
                return;
            }

            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }
    }

    private static void ShowStartupNotice(string message)
    {
        Console.Error.WriteLine(message);
        StartupNoticeApp.Message = message;
        AppBuilder.Configure<StartupNoticeApp>().UsePlatformDetect()
            .StartWithClassicDesktopLifetime(Array.Empty<string>());
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}