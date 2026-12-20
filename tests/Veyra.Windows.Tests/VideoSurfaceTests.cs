using System.Runtime.InteropServices;
using Veyra.App.Player;
using Xunit;

namespace Veyra.Windows.Tests;

/// <summary>
/// Regression tests for the native crash after closing the player (fixed in 0.2.5, commit 80e23f4).
/// <para>
/// The player's WinUI window is an owned window of the <see cref="VideoSurface"/> that mpv draws into. Windows
/// destroys owned windows together with their owner, so destroying the surface while it still owned the player
/// window tore that (already closing) WinUI window down a second time and crashed the process natively, with no
/// managed exception. These tests pin the rule that prevents it: destroying the surface never destroys the window
/// it owns, because the surface always gives up ownership first.
/// </para>
/// </summary>
public sealed class VideoSurfaceTests
{
    [Fact]
    public void DisposingTheSurfaceLeavesTheOwnedWindowAlive()
    {
        if (!OperatingSystem.IsWindows()) return;

        IntPtr owned = CreatePopup();
        try
        {
            using var surface = new VideoSurface();
            surface.Own(owned);
            Assert.Equal(surface.Handle, GetOwner(owned));

            surface.Dispose();

            Assert.True(IsWindow(owned), "Destroying the video surface destroyed the player window it owned (the 0.2.4 close crash).");
            Assert.Equal(IntPtr.Zero, GetOwner(owned));
        }
        finally
        {
            DestroyIfAlive(owned);
        }
    }

    [Fact]
    public void ReleaseDropsOwnershipAndHidesTheSurface()
    {
        if (!OperatingSystem.IsWindows()) return;

        IntPtr owned = CreatePopup();
        var surface = new VideoSurface();
        try
        {
            surface.Own(owned);
            surface.Place(0, 0, 320, 180, visible: true);
            Assert.True(IsWindowVisible(surface.Handle));

            surface.Release();

            Assert.Equal(IntPtr.Zero, GetOwner(owned));
            Assert.False(IsWindowVisible(surface.Handle));
            Assert.True(IsWindow(surface.Handle), "Release must not destroy the surface; mpv may still be drawing into it.");
        }
        finally
        {
            surface.Dispose();
            DestroyIfAlive(owned);
        }
    }

    [Fact]
    public void ReleaseDetachesTheSurfaceFromTheMainWindow()
    {
        if (!OperatingSystem.IsWindows()) return;

        // Docked player: main window -> video surface -> player window. Closing the app destroys the main window,
        // which would take the surface (and mpv's render target) with it unless the surface detaches first.
        IntPtr main = CreatePopup();
        IntPtr player = CreatePopup();
        var surface = new VideoSurface();
        try
        {
            surface.SetOwner(main);
            surface.Own(player);
            Assert.Equal(main, GetOwner(surface.Handle));

            surface.Release();
            Assert.Equal(IntPtr.Zero, GetOwner(surface.Handle));

            Assert.True(DestroyWindow(main));
            Assert.True(IsWindow(surface.Handle), "Closing the main window destroyed the video surface mpv draws into.");
            Assert.True(IsWindow(player));
        }
        finally
        {
            surface.Dispose();
            DestroyIfAlive(player);
            DestroyIfAlive(main);
        }
    }

    [Fact]
    public void CloseSequenceIsSafeWhenRepeatedOrWhenTheOwnedWindowIsAlreadyGone()
    {
        if (!OperatingSystem.IsWindows()) return;

        // Mirrors PlayerWindow.OnClosed: Release as closing starts, Dispose once mpv has stopped. WinUI may have
        // destroyed the player window in between, and Closed can fire twice.
        IntPtr owned = CreatePopup();
        using var surface = new VideoSurface();
        surface.Own(owned);
        surface.Release();
        Assert.True(DestroyWindow(owned));

        surface.Release();
        surface.Dispose();
        surface.Dispose();
        surface.Release();

        Assert.Equal(IntPtr.Zero, surface.Handle);
    }

    [Fact]
    public void ManySurfacesCanBeCreatedAndDestroyed()
    {
        if (!OperatingSystem.IsWindows()) return;

        // Opening and closing the player repeatedly creates a surface each time (the window class is registered once).
        for (int i = 0; i < 5; i++)
        {
            IntPtr owned = CreatePopup();
            using (var surface = new VideoSurface())
            {
                surface.Own(owned);
            }

            Assert.True(IsWindow(owned));
            Assert.True(DestroyWindow(owned));
        }
    }

    private static IntPtr CreatePopup()
    {
        IntPtr hwnd = CreateWindowExW(0, "STATIC", "Veyra test player", WsPopup, 0, 0, 320, 180,
            IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        Assert.NotEqual(IntPtr.Zero, hwnd);
        return hwnd;
    }

    private static void DestroyIfAlive(IntPtr hwnd)
    {
        if (IsWindow(hwnd))
        {
            DestroyWindow(hwnd);
        }
    }

    private static IntPtr GetOwner(IntPtr hwnd) => GetWindowLongPtrW(hwnd, GwlpHwndParent);

    private const uint WsPopup = 0x80000000;
    private const int GwlpHwndParent = -8;

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWindowExW(uint exStyle, string className, string windowName, uint style,
        int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindowLongPtrW(IntPtr hwnd, int index);
}
