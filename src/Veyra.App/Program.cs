using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Veyra.App.Platform;

namespace Veyra.App;

/// <summary>
/// Custom entry point (DISABLE_XAML_GENERATED_MAIN) so a failure during start-up is logged and shown
/// instead of the process vanishing silently.
/// </summary>
public static partial class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        // Velopack's install, update and uninstall hooks must run before anything else.
        Velopack.VelopackApp.Build().Run();
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Fatal(e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Diagnostics.Log("Unobserved task: " + e.Exception);
            e.SetObserved();
        };
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Diagnostics.Log("Exit");
        try
        {
            WinRT.ComWrappersSupport.InitializeComWrappers();
            Application.Start(callback =>
            {
                try
                {
                    var context = new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread());
                    SynchronizationContext.SetSynchronizationContext(context);
                    _ = new App();
                }
#pragma warning disable CA1031 // Start-up failures must be reported, whatever they are.
                catch (Exception ex)
#pragma warning restore CA1031
                {
                    Fatal(ex);
                }
            });
            return 0;
        }
#pragma warning disable CA1031
        catch (Exception ex)
#pragma warning restore CA1031
        {
            Fatal(ex);
            return 1;
        }
    }

    internal static void Fatal(Exception? ex)
    {
        string text = ex?.ToString() ?? "Unknown error";
        Diagnostics.Log("FATAL: " + text);
        _ = MessageBoxW(IntPtr.Zero,
            "Veyra couldn't start.\n\n" + (ex?.Message ?? text) + "\n\nDetails were saved to " +
            Path.Combine(AppPaths.Logs, "veyra.log"),
            "Veyra", 0x10);
        Environment.Exit(1);
    }

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int MessageBoxW(IntPtr hwnd, string text, string caption, uint type);
}
