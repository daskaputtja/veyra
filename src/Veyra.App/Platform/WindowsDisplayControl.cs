using System.Runtime.InteropServices;
using Veyra.Core.Playback;
using Veyra.Presentation.Services;

namespace Veyra.App.Platform;

/// <summary>
/// Refresh rate and HDR switching for the monitor a window is on, through the documented Win32 APIs:
/// <c>ChangeDisplaySettingsEx</c> with <c>CDS_FULLSCREEN</c> (a temporary mode that is never written to the
/// registry, so the saved desktop mode is always the one to go back to) and <c>DisplayConfigSetDeviceInfo</c>
/// for the Windows HDR switch. Every call is best effort and never throws.
/// </summary>
internal sealed partial class WindowsDisplayControl(IntPtr window) : IDisplayControl
{
    public DisplayStatus? Query()
    {
        try
        {
            if (MonitorDevice(window) is not { } device)
            {
                return null;
            }

            var current = NewDevMode();
            if (!EnumDisplaySettingsExW(device, EnumCurrentSettings, ref current, 0))
            {
                return null;
            }

            var modes = new List<DisplayMode>();
            for (int i = 0; ; i++)
            {
                var dm = NewDevMode();
                if (!EnumDisplaySettingsExW(device, i, ref dm, 0))
                {
                    break;
                }

                if (dm.dmBitsPerPel == current.dmBitsPerPel && (dm.dmDisplayFlags & DmInterlaced) == 0 && dm.dmDisplayFrequency > 1)
                {
                    DisplayMode mode = ToMode(dm);
                    if (!modes.Contains(mode))
                    {
                        modes.Add(mode);
                    }
                }
            }

            (bool supported, bool on) = HdrState(device) ?? (false, false);
            return new DisplayStatus(device, ToMode(current), modes, supported, on);
        }
#pragma warning disable CA1031 // Best effort by contract.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            Diagnostics.Log("Display: query failed: " + ex.Message);
            return null;
        }
    }

    public bool SetMode(string deviceName, DisplayMode mode)
    {
        ArgumentNullException.ThrowIfNull(mode);
        try
        {
            // Windows names NTSC rates by the whole number below them (59 for 59.94).
            int frequency = (int)Math.Floor(mode.RefreshHz + 0.01);
            for (int i = 0; ; i++)
            {
                var dm = NewDevMode();
                if (!EnumDisplaySettingsExW(deviceName, i, ref dm, 0))
                {
                    return false;
                }

                if (dm.dmPelsWidth == mode.Width && dm.dmPelsHeight == mode.Height && dm.dmDisplayFrequency == frequency &&
                    (dm.dmDisplayFlags & DmInterlaced) == 0)
                {
                    dm.dmFields = DmPelsWidth | DmPelsHeight | DmDisplayFrequency;
                    int result = ChangeDisplaySettingsExW(deviceName, ref dm, IntPtr.Zero, CdsFullscreen, IntPtr.Zero);
                    if (result != DispChangeSuccessful)
                    {
                        Diagnostics.Log($"Display: ChangeDisplaySettingsEx returned {result}");
                    }

                    return result == DispChangeSuccessful;
                }
            }
        }
#pragma warning disable CA1031
        catch (Exception ex)
#pragma warning restore CA1031
        {
            Diagnostics.Log("Display: mode switch failed: " + ex.Message);
            return false;
        }
    }

    public bool RestoreMode(string deviceName)
    {
        try
        {
            // A null mode returns the display to the mode saved in the registry: the viewer's own desktop mode.
            return ChangeDisplaySettingsExW(deviceName, IntPtr.Zero, IntPtr.Zero, 0, IntPtr.Zero) == DispChangeSuccessful;
        }
#pragma warning disable CA1031
        catch (Exception ex)
#pragma warning restore CA1031
        {
            Diagnostics.Log("Display: mode restore failed: " + ex.Message);
            return false;
        }
    }

    public bool SetHdr(string deviceName, bool enabled)
    {
        try
        {
            if (FindTarget(deviceName) is not { } target)
            {
                return false;
            }

            // Windows 11 24H2 and later: the HDR switch proper. Older Windows: the advanced colour switch, which is HDR there.
            var hdr = new DISPLAYCONFIG_SET_STATE
            {
                header = Header(InfoSetHdrState, Marshal.SizeOf<DISPLAYCONFIG_SET_STATE>(), target),
                value = enabled ? 1u : 0u,
            };
            if (DisplayConfigSetDeviceInfo(ref hdr) == 0)
            {
                return true;
            }

            var legacy = new DISPLAYCONFIG_SET_STATE
            {
                header = Header(InfoSetAdvancedColorState, Marshal.SizeOf<DISPLAYCONFIG_SET_STATE>(), target),
                value = enabled ? 1u : 0u,
            };
            int result = DisplayConfigSetDeviceInfo(ref legacy);
            if (result != 0)
            {
                Diagnostics.Log($"Display: HDR switch returned {result}");
            }

            return result == 0;
        }
#pragma warning disable CA1031
        catch (Exception ex)
#pragma warning restore CA1031
        {
            Diagnostics.Log("Display: HDR switch failed: " + ex.Message);
            return false;
        }
    }

    /// <summary>Whether the display can do HDR and whether Windows HDR is on now; null if unknown.</summary>
    private static (bool Supported, bool On)? HdrState(string device)
    {
        if (FindTarget(device) is not { } target)
        {
            return null;
        }

        var info2 = new DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO_2
        {
            header = Header(InfoGetAdvancedColorInfo2, Marshal.SizeOf<DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO_2>(), target),
        };
        if (DisplayConfigGetDeviceInfo(ref info2) == 0)
        {
            bool supported = (info2.value & (1u << 4)) != 0; // highDynamicRangeSupported
            return (supported, info2.activeColorMode == ColorModeHdr);
        }

        var info = new DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO
        {
            header = Header(InfoGetAdvancedColorInfo, Marshal.SizeOf<DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO>(), target),
        };
        if (DisplayConfigGetDeviceInfo(ref info) != 0)
        {
            return null;
        }

        // advancedColorSupported, advancedColorEnabled, wideColorEnforced (SDR colour management, not HDR).
        bool wideOnly = (info.value & 4u) != 0;
        return ((info.value & 1u) != 0 && !wideOnly, (info.value & 2u) != 0 && !wideOnly);
    }

    /// <summary>The DisplayConfig target (monitor) shown by the GDI source <paramref name="device"/> (\\.\DISPLAY1).</summary>
    private static (LUID Adapter, uint Id)? FindTarget(string device)
    {
        if (GetDisplayConfigBufferSizes(QdcOnlyActivePaths, out uint pathCount, out uint modeCount) != 0)
        {
            return null;
        }

        var paths = new DISPLAYCONFIG_PATH_INFO[pathCount];
        var modes = new DISPLAYCONFIG_MODE_INFO[modeCount];
        if (QueryDisplayConfig(QdcOnlyActivePaths, ref pathCount, paths, ref modeCount, modes, IntPtr.Zero) != 0)
        {
            return null;
        }

        for (int i = 0; i < pathCount; i++)
        {
            DISPLAYCONFIG_PATH_INFO path = paths[i];
            var source = new DISPLAYCONFIG_SOURCE_DEVICE_NAME
            {
                header = Header(InfoGetSourceName, Marshal.SizeOf<DISPLAYCONFIG_SOURCE_DEVICE_NAME>(), (path.sourceAdapterId, path.sourceId)),
            };
            if (DisplayConfigGetDeviceInfo(ref source) == 0 &&
                string.Equals(source.viewGdiDeviceName, device, StringComparison.OrdinalIgnoreCase))
            {
                return (path.targetAdapterId, path.targetId);
            }
        }

        return null;
    }

    private static string? MonitorDevice(IntPtr hwnd)
    {
        IntPtr monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
        var info = new MONITORINFOEXW { cbSize = (uint)Marshal.SizeOf<MONITORINFOEXW>(), szDevice = string.Empty };
        return monitor != IntPtr.Zero && GetMonitorInfoW(monitor, ref info) ? info.szDevice : null;
    }

    private static DisplayMode ToMode(DEVMODEW dm) =>
        new((int)dm.dmPelsWidth, (int)dm.dmPelsHeight, DisplayMode.FromWindowsFrequency((int)dm.dmDisplayFrequency));

    private static DEVMODEW NewDevMode() => new()
    {
        dmDeviceName = string.Empty,
        dmFormName = string.Empty,
        dmSize = (ushort)Marshal.SizeOf<DEVMODEW>(),
    };

    private static DISPLAYCONFIG_DEVICE_INFO_HEADER Header(uint type, int size, (LUID Adapter, uint Id) target) => new()
    {
        type = type,
        size = (uint)size,
        adapterId = target.Adapter,
        id = target.Id,
    };

    private const int EnumCurrentSettings = -1;
    private const uint DmInterlaced = 0x2;
    private const uint DmPelsWidth = 0x80000;
    private const uint DmPelsHeight = 0x100000;
    private const uint DmDisplayFrequency = 0x400000;
    private const uint CdsFullscreen = 0x4;
    private const int DispChangeSuccessful = 0;
    private const uint MonitorDefaultToNearest = 2;
    private const uint QdcOnlyActivePaths = 2;
    private const uint InfoGetSourceName = 1;
    private const uint InfoGetAdvancedColorInfo = 9;
    private const uint InfoSetAdvancedColorState = 10;
    private const uint InfoGetAdvancedColorInfo2 = 15;
    private const uint InfoSetHdrState = 16;
    private const uint ColorModeHdr = 2;

#pragma warning disable CA1707, IDE1006, CS0649 // Win32 names, as in wingdi.h.
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DEVMODEW
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmDeviceName;
        public ushort dmSpecVersion;
        public ushort dmDriverVersion;
        public ushort dmSize;
        public ushort dmDriverExtra;
        public uint dmFields;
        public int dmPositionX;
        public int dmPositionY;
        public uint dmDisplayOrientation;
        public uint dmDisplayFixedOutput;
        public short dmColor;
        public short dmDuplex;
        public short dmYResolution;
        public short dmTTOption;
        public short dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmFormName;
        public ushort dmLogPixels;
        public uint dmBitsPerPel;
        public uint dmPelsWidth;
        public uint dmPelsHeight;
        public uint dmDisplayFlags;
        public uint dmDisplayFrequency;
        public uint dmICMMethod;
        public uint dmICMIntent;
        public uint dmMediaType;
        public uint dmDitherType;
        public uint dmReserved1;
        public uint dmReserved2;
        public uint dmPanningWidth;
        public uint dmPanningHeight;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MONITORINFOEXW
    {
        public uint cbSize;
        public int rcMonitorLeft;
        public int rcMonitorTop;
        public int rcMonitorRight;
        public int rcMonitorBottom;
        public int rcWorkLeft;
        public int rcWorkTop;
        public int rcWorkRight;
        public int rcWorkBottom;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string szDevice;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LUID
    {
        public uint LowPart;
        public int HighPart;
    }

    /// <summary>72 bytes: source and target info plus flags (wingdi.h DISPLAYCONFIG_PATH_INFO).</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_PATH_INFO
    {
        public LUID sourceAdapterId;
        public uint sourceId;
        public uint sourceModeInfoIdx;
        public uint sourceStatusFlags;
        public LUID targetAdapterId;
        public uint targetId;
        public uint targetModeInfoIdx;
        public uint outputTechnology;
        public uint rotation;
        public uint scaling;
        public uint refreshRateNumerator;
        public uint refreshRateDenominator;
        public uint scanLineOrdering;
        public int targetAvailable;
        public uint targetStatusFlags;
        public uint flags;
    }

    /// <summary>64 bytes; only its size matters here.</summary>
    [StructLayout(LayoutKind.Sequential, Size = 64)]
    private struct DISPLAYCONFIG_MODE_INFO
    {
        public uint infoType;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_DEVICE_INFO_HEADER
    {
        public uint type;
        public uint size;
        public LUID adapterId;
        public uint id;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAYCONFIG_SOURCE_DEVICE_NAME
    {
        public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string viewGdiDeviceName;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO
    {
        public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
        public uint value;
        public uint colorEncoding;
        public uint bitsPerColorChannel;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO_2
    {
        public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
        public uint value;
        public uint colorEncoding;
        public uint bitsPerColorChannel;
        public uint activeColorMode;
    }

    /// <summary>Both DISPLAYCONFIG_SET_ADVANCED_COLOR_STATE and DISPLAYCONFIG_SET_HDR_STATE: a header and one flag word.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_SET_STATE
    {
        public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
        public uint value;
    }
#pragma warning restore CA1707, IDE1006, CS0649

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplaySettingsExW(string deviceName, int modeNum, ref DEVMODEW devMode, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int ChangeDisplaySettingsExW(string deviceName, ref DEVMODEW devMode, IntPtr hwnd, uint flags, IntPtr param);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int ChangeDisplaySettingsExW(string deviceName, IntPtr devMode, IntPtr hwnd, uint flags, IntPtr param);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfoW(IntPtr monitor, ref MONITORINFOEXW info);

    [DllImport("user32.dll")]
    private static extern int GetDisplayConfigBufferSizes(uint flags, out uint pathCount, out uint modeCount);

    [DllImport("user32.dll")]
    private static extern int QueryDisplayConfig(uint flags, ref uint pathCount, [Out] DISPLAYCONFIG_PATH_INFO[] paths,
        ref uint modeCount, [Out] DISPLAYCONFIG_MODE_INFO[] modes, IntPtr topologyId);

    [DllImport("user32.dll")]
    private static extern int DisplayConfigGetDeviceInfo(ref DISPLAYCONFIG_SOURCE_DEVICE_NAME request);

    [DllImport("user32.dll")]
    private static extern int DisplayConfigGetDeviceInfo(ref DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO request);

    [DllImport("user32.dll")]
    private static extern int DisplayConfigGetDeviceInfo(ref DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO_2 request);

    [DllImport("user32.dll")]
    private static extern int DisplayConfigSetDeviceInfo(ref DISPLAYCONFIG_SET_STATE request);
}
