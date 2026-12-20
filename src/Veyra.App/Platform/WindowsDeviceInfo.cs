using Microsoft.UI.Xaml;
using Veyra.Core.Playback;
using Veyra.Presentation.Services;

namespace Veyra.App.Platform;

/// <summary>Facts about this PC for the playback capability advertisement.</summary>
public sealed class WindowsDeviceInfo : IDeviceInfo
{
    private Window? _window;

    public string OsVersion { get; } = Environment.OSVersion.Version.ToString(3);

    public string DeviceName { get; } = Environment.MachineName;

    public string CacheDirectory => Path.Combine(AppPaths.Cache, "Subtitles");

    public void Attach(Window window) => _window = window;

    public DeviceEnvironment Current() => new(
        AppInfo.Version,
        AppInfo.Build,
        AppInfo.Channel,
        OsVersion,
        null,
        null,
        null,
        "libmpv",
        (string[])["h264", "hevc", "vp9", "av1"],
        IsHdrOn(),
        DisplayId(),
        "speaker",
        null);

    /// <summary>
    /// True when Windows HDR is on for the monitor the main window is on, or when the player will turn it on
    /// for HDR videos (Settings → Windows HDR) and that monitor can do HDR.
    /// </summary>
    private bool IsHdrOn()
    {
        try
        {
            if (_window is null)
            {
                return false;
            }

            var display = Microsoft.Graphics.Display.DisplayInformation.CreateForWindowId(_window.AppWindow.Id);
            var color = display.GetAdvancedColorInfo();
            const Microsoft.Graphics.Display.DisplayAdvancedColorKind hdr = Microsoft.Graphics.Display.DisplayAdvancedColorKind.HighDynamicRange;
            return color.CurrentAdvancedColorKind == hdr ||
                   (App.Session.Preferences.HdrSwitching == nameof(HdrSwitching.Auto) && color.IsAdvancedColorKindAvailable(hdr));
        }
#pragma warning disable CA1031 // HDR detection is best effort; SDR is the safe answer.
        catch (Exception)
#pragma warning restore CA1031
        {
            return false;
        }
    }

    private string? DisplayId()
    {
        try
        {
            return _window is null ? null : Microsoft.UI.Windowing.DisplayArea.GetFromWindowId(_window.AppWindow.Id, Microsoft.UI.Windowing.DisplayAreaFallback.Primary).DisplayId.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
#pragma warning disable CA1031
        catch (Exception)
#pragma warning restore CA1031
        {
            return null;
        }
    }
}
