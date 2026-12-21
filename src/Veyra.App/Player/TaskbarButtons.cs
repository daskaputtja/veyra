using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using Veyra.App.Platform;
using Veyra.Presentation.ViewModels;
using WinUIEx.Messaging;

namespace Veyra.App.Player;

/// <summary>
/// Play/Pause and Next episode buttons in the main window's taskbar thumbnail (hover Veyra's taskbar icon while
/// something plays). They belong to the main window because the docked player has no taskbar entry of its own.
/// </summary>
/// <remarks>
/// Windows only lets a window add thumbnail buttons once, so they are added with the first player and hidden,
/// not removed, when it closes. If Explorer restarts, the taskbar sends <c>TaskbarButtonCreated</c> and they are
/// added again. Everything here is cosmetic: failures are logged and never reach the player.
/// </remarks>
internal sealed partial class TaskbarButtons : IDisposable
{
    private const uint PlayPauseId = 1;
    private const uint NextId = 2;
    private const int WmCommand = 0x0111;
    private const int ThbnClicked = 0x1800;

    private static readonly uint TaskbarButtonCreated = RegisterWindowMessageW("TaskbarButtonCreated");

    private readonly IntPtr _hwnd;
    private readonly WindowMessageMonitor _messages;
    private readonly ITaskbarList3 _taskbar;
    private readonly IntPtr _playIcon;
    private readonly IntPtr _pauseIcon;
    private readonly IntPtr _nextIcon;
    private PlayerViewModel? _player;
    private bool _added;
    private bool _disposed;

    private TaskbarButtons(IntPtr hwnd, ITaskbarList3 taskbar)
    {
        _hwnd = hwnd;
        _taskbar = taskbar;
        int size = GetSystemMetricsForDpi(SmCxSmIcon, GetDpiForWindow(hwnd));
        _playIcon = LoadIcon("play.ico", size);
        _pauseIcon = LoadIcon("pause.ico", size);
        _nextIcon = LoadIcon("next.ico", size);
        _messages = new WindowMessageMonitor(hwnd);
        _messages.WindowMessageReceived += OnMessage;
    }

    /// <summary>Connects to the taskbar for <paramref name="hwnd"/>, or returns null if it can't (logged).</summary>
    public static TaskbarButtons? TryCreate(IntPtr hwnd)
    {
        try
        {
            return new TaskbarButtons(hwnd, CreateTaskbarList());
        }
#pragma warning disable CA1031 // Taskbar buttons are optional; the app must start without them.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            Diagnostics.Log("Taskbar buttons unavailable: " + ex.Message);
            return null;
        }
    }

    /// <summary>Shows the buttons for <paramref name="player"/>, replacing any player shown before.</summary>
    public void Attach(PlayerViewModel player)
    {
        if (_disposed)
        {
            return;
        }

        Unsubscribe();
        _player = player;
        _player.PropertyChanged += OnPlayerChanged;
        Apply();
    }

    /// <summary>Hides the buttons if they still belong to <paramref name="player"/> (a newer player keeps them).</summary>
    public void Detach(PlayerViewModel player)
    {
        if (_disposed || !ReferenceEquals(_player, player))
        {
            return;
        }

        Unsubscribe();
        Apply();
    }

    private void Unsubscribe()
    {
        if (_player is not null)
        {
            _player.PropertyChanged -= OnPlayerChanged;
            _player = null;
        }
    }

    private void OnPlayerChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PlayerViewModel.IsPaused) or nameof(PlayerViewModel.HasUpNext))
        {
            Apply();
        }
    }

    private void OnMessage(object? sender, WindowMessageEventArgs e)
    {
        if (e.Message.MessageId == TaskbarButtonCreated)
        {
            // A new taskbar button (Explorer restarted): it has none of ours yet.
            _added = false;
            Apply();
            return;
        }

        if (e.Message.MessageId != WmCommand || (int)(((ulong)e.Message.WParam >> 16) & 0xFFFF) != ThbnClicked)
        {
            return;
        }

        PlayerViewModel? player = _player;
        if (player is null)
        {
            return;
        }

        e.Handled = true;
        switch ((uint)((ulong)e.Message.WParam & 0xFFFF))
        {
            case PlayPauseId:
                player.TogglePauseCommand.Execute(null);
                break;
            case NextId when player.HasUpNext:
                player.PlayNextCommand.Execute(null);
                break;
        }
    }

    /// <summary>Brings the buttons in line with the player: hidden with no player, Next only when there is one.</summary>
    private unsafe void Apply()
    {
        if (_disposed || (!_added && _player is null))
        {
            return;
        }

        PlayerViewModel? player = _player;
        bool paused = player?.IsPaused ?? false;
        THUMBBUTTON* buttons = stackalloc THUMBBUTTON[2];
        buttons[0] = Button(PlayPauseId, paused ? _playIcon : _pauseIcon, paused ? "Play" : "Pause", visible: player is not null);
        buttons[1] = Button(NextId, _nextIcon, "Next episode", visible: player?.HasUpNext == true);

        int hr = _added ? _taskbar.ThumbBarUpdateButtons(_hwnd, 2, buttons) : _taskbar.ThumbBarAddButtons(_hwnd, 2, buttons);
        if (hr < 0)
        {
            Diagnostics.Log($"Taskbar buttons: {(_added ? "update" : "add")} failed (0x{hr:X8})");
            return;
        }

        if (!_added)
        {
            Diagnostics.Log("Taskbar buttons: added");
        }

        _added = true;
    }

    private static unsafe THUMBBUTTON Button(uint id, IntPtr icon, string tip, bool visible)
    {
        var button = new THUMBBUTTON
        {
            dwMask = ThbIcon | ThbTooltip | ThbFlags,
            iId = id,
            hIcon = icon,
            dwFlags = visible ? ThbfEnabled : ThbfHidden,
        };
        tip.AsSpan(0, Math.Min(tip.Length, 259)).CopyTo(new Span<char>(button.szTip, 260));
        return button;
    }

    private static IntPtr LoadIcon(string file, int size)
    {
        string path = Path.Combine(AppContext.BaseDirectory, "Assets", "Taskbar", file);
        IntPtr icon = LoadImageW(IntPtr.Zero, path, ImageIcon, size, size, LrLoadFromFile);
        if (icon == IntPtr.Zero)
        {
            Diagnostics.Log($"Taskbar buttons: could not load {file} (error {Marshal.GetLastPInvokeError()})");
        }

        return icon;
    }

    private static unsafe ITaskbarList3 CreateTaskbarList()
    {
        Guid clsid = new("56FDF344-FD6D-11D0-958A-006097C9A090");
        Guid iid = typeof(ITaskbarList3).GUID;
        Marshal.ThrowExceptionForHR(CoCreateInstance(&clsid, IntPtr.Zero, ClsctxInprocServer, &iid, out IntPtr unknown));
        try
        {
            var list = (ITaskbarList3)new StrategyBasedComWrappers().GetOrCreateObjectForComInstance(unknown, CreateObjectFlags.None);
            Marshal.ThrowExceptionForHR(list.HrInit());
            return list;
        }
        finally
        {
            Marshal.Release(unknown);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        Unsubscribe();
        _disposed = true;
        _messages.WindowMessageReceived -= OnMessage;
        _messages.Dispose();
        foreach (IntPtr icon in new[] { _playIcon, _pauseIcon, _nextIcon })
        {
            if (icon != IntPtr.Zero)
            {
                DestroyIcon(icon);
            }
        }
    }

    private const uint ThbIcon = 0x2;
    private const uint ThbTooltip = 0x4;
    private const uint ThbFlags = 0x8;
    private const uint ThbfEnabled = 0x0;
    private const uint ThbfHidden = 0x8;
    private const uint ImageIcon = 1;
    private const uint LrLoadFromFile = 0x10;
    private const int SmCxSmIcon = 49;
    private const uint ClsctxInprocServer = 0x1;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal unsafe struct THUMBBUTTON
    {
        public uint dwMask;
        public uint iId;
        public uint iBitmap;
        public IntPtr hIcon;
        public fixed char szTip[260];
        public uint dwFlags;
    }

    /// <summary>ITaskbarList3, declared up to the thumbnail toolbar calls (vtable order matters, later members are unused).</summary>
    [GeneratedComInterface]
    [Guid("EA1AFB91-9E28-4B86-90E9-9E9F8A5EEFAF")]
    internal unsafe partial interface ITaskbarList3
    {
        // ITaskbarList
        [PreserveSig] int HrInit();
        [PreserveSig] int AddTab(IntPtr hwnd);
        [PreserveSig] int DeleteTab(IntPtr hwnd);
        [PreserveSig] int ActivateTab(IntPtr hwnd);
        [PreserveSig] int SetActiveAlt(IntPtr hwnd);

        // ITaskbarList2
        [PreserveSig] int MarkFullscreenWindow(IntPtr hwnd, int fullscreen);

        // ITaskbarList3
        [PreserveSig] int SetProgressValue(IntPtr hwnd, ulong completed, ulong total);
        [PreserveSig] int SetProgressState(IntPtr hwnd, int flags);
        [PreserveSig] int RegisterTab(IntPtr tab, IntPtr mdi);
        [PreserveSig] int UnregisterTab(IntPtr tab);
        [PreserveSig] int SetTabOrder(IntPtr tab, IntPtr insertBefore);
        [PreserveSig] int SetTabActive(IntPtr tab, IntPtr mdi, uint reserved);
        [PreserveSig] int ThumbBarAddButtons(IntPtr hwnd, uint count, THUMBBUTTON* buttons);
        [PreserveSig] int ThumbBarUpdateButtons(IntPtr hwnd, uint count, THUMBBUTTON* buttons);
    }

    [LibraryImport("ole32.dll")]
    private static unsafe partial int CoCreateInstance(Guid* clsid, IntPtr outer, uint context, Guid* iid, out IntPtr instance);

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint RegisterWindowMessageW(string name);

    [LibraryImport("user32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial IntPtr LoadImageW(IntPtr instance, string name, uint type, int cx, int cy, uint flags);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyIcon(IntPtr icon);

    [LibraryImport("user32.dll")]
    private static partial uint GetDpiForWindow(IntPtr hwnd);

    [LibraryImport("user32.dll")]
    private static partial int GetSystemMetricsForDpi(int index, uint dpi);
}
