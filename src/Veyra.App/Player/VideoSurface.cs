using System.Runtime.InteropServices;

namespace Veyra.App.Player;

/// <summary>
/// A plain Win32 window mpv renders into (its <c>wid</c>). Kept separate from XAML so mpv can use its
/// own D3D11 swap chain: full GPU rendering, HDR output and no copies. The XAML controls window is
/// owned by this window, so Windows keeps it directly above the video; this window is in turn owned by
/// the main window, so the player stays above the app, moves with it and minimises with it.
/// </summary>
internal sealed partial class VideoSurface : IDisposable
{
    private const string ClassName = "VeyraVideoSurface";
    private static readonly WndProc Proc = WindowProc;
    private static bool _registered;

    public VideoSurface()
    {
        IntPtr instance = GetModuleHandleW(IntPtr.Zero);
        if (!_registered)
        {
            var wc = new WNDCLASSEXW
            {
                cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
                lpfnWndProc = Marshal.GetFunctionPointerForDelegate(Proc),
                hInstance = instance,
                hbrBackground = GetStockObject(BlackBrush),
                hCursor = LoadCursorW(IntPtr.Zero, IdcArrow),
                lpszClassName = ClassName,
            };
            if (RegisterClassExW(ref wc) == 0)
            {
                throw new InvalidOperationException($"RegisterClassEx failed: {Marshal.GetLastWin32Error()}");
            }

            _registered = true;
        }

        Handle = CreateWindowExW(WsExToolWindow | WsExNoActivate, ClassName, "Veyra video", WsPopup | WsClipChildren,
            0, 0, 1280, 720, IntPtr.Zero, IntPtr.Zero, instance, IntPtr.Zero);
        if (Handle == IntPtr.Zero)
        {
            throw new InvalidOperationException($"CreateWindowEx failed: {Marshal.GetLastWin32Error()}");
        }
    }

    public IntPtr Handle { get; private set; }

    /// <summary>Places the video exactly under a screen rectangle (the controls window's client area).</summary>
    public void Place(int x, int y, int width, int height, bool visible)
    {
        SetWindowPos(Handle, IntPtr.Zero, x, y, Math.Max(1, width), Math.Max(1, height),
            SwpNoZOrder | SwpNoActivate | (visible ? SwpShowWindow : SwpHideWindow));
    }

    /// <summary>Makes <paramref name="owned"/> an owned window of this surface (it then always stays above it).</summary>
    public void Own(IntPtr owned)
    {
        SetWindowLongPtrW(owned, GwlpHwndParent, Handle);
        _owned = owned;
    }

    private IntPtr _owned;

    /// <summary>Makes this surface an owned window of <paramref name="owner"/> (the main window).</summary>
    public void SetOwner(IntPtr owner) => SetWindowLongPtrW(Handle, GwlpHwndParent, owner);

    /// <summary>
    /// Hides the surface, gives up ownership of the window it owns and detaches from its own owner. Must happen
    /// before <see cref="Dispose"/>: destroying an owner makes Windows destroy its owned windows, and tearing down
    /// a WinUI window that is already closing crashes natively. Detaching from the main window means closing the
    /// app can't destroy this surface while mpv is still drawing into it.
    /// </summary>
    public void Release()
    {
        if (Handle == IntPtr.Zero)
        {
            return;
        }

        if (_owned != IntPtr.Zero && IsWindow(_owned))
        {
            SetWindowLongPtrW(_owned, GwlpHwndParent, IntPtr.Zero);
        }

        _owned = IntPtr.Zero;
        SetWindowLongPtrW(Handle, GwlpHwndParent, IntPtr.Zero);
        SetWindowPos(Handle, IntPtr.Zero, 0, 0, 0, 0, SwpNoZOrder | SwpNoActivate | SwpNoMove | SwpNoSize | SwpHideWindow);
    }

    public void Dispose()
    {
        if (Handle != IntPtr.Zero)
        {
            Release();
            DestroyWindow(Handle);
            Handle = IntPtr.Zero;
        }
    }

    /// <summary>Screen-space client rectangle of a window.</summary>
    public static (int X, int Y, int Width, int Height) ClientRect(IntPtr hwnd)
    {
        GetClientRect(hwnd, out RECT rect);
        var origin = new POINT { X = 0, Y = 0 };
        ClientToScreen(hwnd, ref origin);
        return (origin.X, origin.Y, rect.Right - rect.Left, rect.Bottom - rect.Top);
    }

    /// <summary>Hides the mouse pointer until it next moves.</summary>
    public static void HideCursorUntilMove() => SetCursor(IntPtr.Zero);

    private static IntPtr WindowProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam) =>
        msg == WmEraseBkgnd ? 1 : DefWindowProcW(hwnd, msg, wParam, lParam);

    private const uint WsPopup = 0x80000000;
    private const uint WsClipChildren = 0x02000000;
    private const uint WsExToolWindow = 0x00000080;
    private const uint WsExNoActivate = 0x08000000;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpShowWindow = 0x0040;
    private const uint SwpHideWindow = 0x0080;
    private const int GwlpHwndParent = -8;
    private const int BlackBrush = 4;
    private const uint WmEraseBkgnd = 0x0014;
    private static readonly IntPtr IdcArrow = 32512;

    private delegate IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEXW
    {
        public uint cbSize;
        public uint style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern ushort RegisterClassExW(ref WNDCLASSEXW wc);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWindowExW(uint exStyle, string className, string windowName, uint style,
        int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

    [DllImport("user32.dll")]
    private static extern IntPtr DefWindowProcW(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern IntPtr SetWindowLongPtrW(IntPtr hwnd, int index, IntPtr value);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetClientRect(IntPtr hwnd, out RECT rect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ClientToScreen(IntPtr hwnd, ref POINT point);

    [DllImport("user32.dll")]
    private static extern IntPtr SetCursor(IntPtr cursor);

    [DllImport("user32.dll")]
    private static extern IntPtr LoadCursorW(IntPtr instance, IntPtr name);

    [DllImport("gdi32.dll")]
    private static extern IntPtr GetStockObject(int index);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetModuleHandleW(IntPtr name);
}
