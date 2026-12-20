using Microsoft.UI.Xaml;
using Veyra.App.Platform;
using Veyra.Core.Http;
using Veyra.Presentation.Services;

namespace Veyra.App;

/// <summary>Composition root: builds the session and platform services, then opens the main window.</summary>
public partial class App : Application
{
    public App()
    {
        InitializeComponent();
        UnhandledException += (_, e) =>
        {
            Diagnostics.Log("Unhandled: " + e.Exception);
            e.Handled = true;
        };
    }

    public static AppSession Session { get; private set; } = null!;

    public static WindowsDeviceInfo Device { get; private set; } = null!;

    public static MainWindow MainWindow { get; private set; } = null!;

    public static Updates Updates { get; } = new();

    public static PartyService Party { get; private set; } = null!;

    private static readonly DispatcherTimer UpdateTimer = new() { Interval = TimeSpan.FromHours(6) };

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        try
        {
            Launch();
        }
#pragma warning disable CA1031 // Start-up failures must be reported, whatever they are.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            Program.Fatal(ex);
        }
    }

    private static void Launch()
    {
        Veyra.Presentation.ViewModels.ViewModelBase.ErrorLogged += (sender, ex) => Diagnostics.Log($"{sender?.GetType().Name}: {ex}");
        Diagnostics.Log($"Starting Veyra {AppInfo.Version} on Windows {Environment.OSVersion.Version}");
        var settings = new JsonSettingsStore(AppPaths.Data);
        var secrets = new DpapiSecretStore(AppPaths.Data);
        Device = new WindowsDeviceInfo();
        DeviceRecord device = settings.Read<DeviceRecord>("device") ?? new DeviceRecord(ClientIdentity.NewDeviceId());
        settings.Write("device", device);

        var identity = new ClientIdentity(device.DeviceId, Device.DeviceName, AppInfo.Version, Device.OsVersion, AppInfo.Build, AppInfo.Channel);
        Session = new AppSession(identity, secrets, settings);
        MainWindow = new MainWindow();
        Party = new PartyService(Session, MainWindow, MainWindow.UiThread);
        MainWindow.HookParty();
        Device.Attach(MainWindow);
        // Pages read App.MainWindow, so the first page opens only once it is assigned.
        MainWindow.ShowOnboarding();
        MainWindow.Activate();
        if (Environment.GetCommandLineArgs().Contains(MainWindow.SmokePlayerArgument, StringComparer.Ordinal))
        {
            _ = MainWindow.RunPlayerSmokeTestAsync();
            return;
        }

        if (Session.Preferences.AutoUpdate && Updates.State != UpdateState.NotInstalled)
        {
            // A quiet check shortly after start, then every few hours while Veyra stays open.
            var first = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
            first.Tick += (_, _) =>
            {
                first.Stop();
                _ = Updates.CheckAsync();
            };
            first.Start();
            UpdateTimer.Tick += (_, _) => _ = Updates.CheckAsync();
            UpdateTimer.Start();
        }
    }

    private sealed record DeviceRecord(string DeviceId);
}
