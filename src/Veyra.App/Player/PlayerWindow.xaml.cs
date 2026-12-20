using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using Veyra.App.Platform;
using Veyra.Core.Playback;
using Veyra.Mpv;
using Veyra.Presentation.Playback;
using Veyra.Presentation.Services;
using Veyra.Presentation.ViewModels;
using Windows.System;
using WinRT.Interop;

namespace Veyra.App.Player;

/// <summary>
/// The player: a transparent WinUI window holding the controls, owned by a native
/// <see cref="VideoSurface"/> that mpv renders into. The surface follows this window's client area.
/// It is docked into the main window (borderless, filling the app below its title bar and following it as it
/// moves, resizes or minimises), so it looks and behaves like part of the app; full screen undocks it until it ends.
/// </summary>
public sealed partial class PlayerWindow : Window
{
    private static readonly TimeSpan HideAfter = TimeSpan.FromSeconds(3);
    private readonly VideoSurface _video = new();
    private readonly DispatcherTimer _hideTimer = new() { Interval = HideAfter };
    private readonly IntPtr _hwnd;
    private MpvPlayer? _mpv;
    private bool _scrubbing;
    private bool _closing;
    private readonly SystemMediaControls? _media;
    private readonly MainWindow _owner;
    private readonly OverlappedPresenter _docked;

    /// <summary>Media keys and the Windows media overlay. Optional: the player works without them.</summary>
    private SystemMediaControls? CreateMediaControls()
    {
        try
        {
            return new SystemMediaControls(ViewModel, DispatcherQueue);
        }
#pragma warning disable CA1031 // A missing media session must never stop playback.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            Diagnostics.Log("Media controls unavailable: " + ex.Message);
            return null;
        }
    }
    private string? _previewSheet;

    public PlayerWindow(PlayerRoute route, MainWindow owner)
    {
        ArgumentNullException.ThrowIfNull(route);
        PlayRequest request = route.Request;
        ArgumentNullException.ThrowIfNull(owner);
        ViewModel = new PlayerViewModel(App.Session, owner, owner.UiThread, App.Device);
        InitializeComponent();
        _hwnd = WindowNative.GetWindowHandle(this);

        // HDR and refresh-rate switching for the monitor this window is on (Settings decide whether any happens).
        ViewModel.Display = new DisplayMatcher(new WindowsDisplayControl(_hwnd), () => App.Session.Preferences, Diagnostics.Log);
        AppDomain.CurrentDomain.ProcessExit += OnProcessExit;

        SystemBackdrop = new WinUIEx.TransparentTintBackdrop();
        AppWindow.SetIcon(System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "Veyra.ico"));

        // Docked: no frame of its own and no separate taskbar or Alt+Tab entry. The main window's title bar
        // moves, resizes and closes the app; this window just fills the area below it.
        _owner = owner;
        _docked = OverlappedPresenter.Create();
        _docked.SetBorderAndTitleBar(false, false);
        _docked.IsResizable = false;
        _docked.IsMaximizable = false;
        _docked.IsMinimizable = false;
        AppWindow.SetPresenter(_docked);
        AppWindow.IsShownInSwitchers = false;

        // Window order, bottom to top: main window, video surface, this window. Owned windows always sit above
        // their owner and hide with it when it is minimised.
        _video.SetOwner(owner.Handle);
        _video.Own(_hwnd);
        owner.AppWindow.Changed += OnOwnerChanged;
        Dock();
        AppWindow.Changed += (_, args) =>
        {
            if (args.DidPositionChange || args.DidSizeChange || args.DidPresenterChange || args.DidVisibilityChange)
            {
                SyncVideo();
            }
        };
        Activated += (_, _) => SyncVideo();
        Closed += OnClosed;
        _media = CreateMediaControls();

        ViewModel.CloseRequested += (_, _) => Close();
        ViewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(PlayerViewModel.Duration))
            {
                DrawChapterTicks();
            }
            else if (e.PropertyName is nameof(PlayerViewModel.ProgressFraction))
            {
                PlaceThumb(ViewModel.ProgressFraction);
            }
        };
        SeekArea.SizeChanged += (_, _) =>
        {
            DrawChapterTicks();
            PlaceThumb(ViewModel.ProgressFraction);
        };
        _hideTimer.Tick += (_, _) => HideControls();

        if (App.Session.Preferences.StartPlayerFullScreen)
        {
            ToggleFullScreen();
        }

        SyncVideo();
        _ = StartAsync(request, route.Party ? App.Party.Current : null);
    }

    public PlayerViewModel ViewModel { get; }

    /// <summary>True while the player sits inside the main window (not full screen, not closing).</summary>
    public bool IsDocked => !_closing && AppWindow.Presenter.Kind != AppWindowPresenterKind.FullScreen;

    private void OnOwnerChanged(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (args.DidPositionChange || args.DidSizeChange || args.DidPresenterChange)
        {
            Dock();
        }
    }

    /// <summary>Fits this window to the main window's content area (unless full screen or closing).</summary>
    private void Dock()
    {
        if (!IsDocked)
        {
            return;
        }

        if (_owner.AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized })
        {
            // Windows hides owned windows with their owner; the size comes back with the restore.
            return;
        }

        AppWindow.MoveAndResize(_owner.PlayerArea());
        SyncVideo();
    }

    private async Task StartAsync(PlayRequest request, Veyra.Core.WatchParty.WatchPartySession? party)
    {
        try
        {
            Diagnostics.Log($"Player: opening {request.ContentId} (resume={request.Resume}, file={request.FileId ?? "default"})");
            ViewModel.StyleSkipped += (_, names) => Diagnostics.Log("Player: this mpv lacks subtitle properties: " + names);
            ViewModel.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(PlayerViewModel.StreamInfo) && ViewModel.StreamInfo.Length > 0)
                {
                    Diagnostics.Log("Player: plan " + ViewModel.StreamInfo);
                }
                else if (e.PropertyName == nameof(PlayerViewModel.ErrorMessage) && ViewModel.ErrorMessage is { } error)
                {
                    Diagnostics.Log("Player: error " + error);
                }
            };
            _mpv = MpvPlayer.Create(ViewModel.CreatePlayerOptions(_video.Handle));
            Diagnostics.Log($"Player: mpv {_mpv.GetString("mpv-version")} started");
            _mpv.Log += (_, e) =>
            {
                if (e.Level is "fatal" or "error" or "warn" || e.Prefix is "cplayer" or "vo/gpu-next" or "vd" or "ad" or "ao" or "ffmpeg")
                {
                    Diagnostics.Log($"mpv[{e.Level}] {e.Prefix}: {e.Text}");
                }
            };
            if (party is not null)
            {
                Diagnostics.Log($"Player: joining Watch Party {party.RoomId} playback");
                await ViewModel.StartPartyAsync(_mpv, party);
            }
            else
            {
                await ViewModel.StartAsync(_mpv, request);
            }
        }
        catch (DllNotFoundException)
        {
            ViewModel.ErrorMessage = "The video engine (libmpv-2.dll) is missing from Veyra's folder. Reinstall Veyra.";
        }
        catch (MpvException ex)
        {
            Diagnostics.Log("mpv init failed: " + ex);
            ViewModel.ErrorMessage = "The video engine couldn't start: " + ex.Message;
        }
#pragma warning disable CA1031 // Nothing awaits this start-up, so a failure here would vanish unseen; show it instead.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            Diagnostics.Log("Player: start failed: " + ex);
            ViewModel.ErrorMessage = "Playback couldn't start: " + ex.Message;
        }

        if (_closing)
        {
            return;
        }

        Surface.Focus(FocusState.Programmatic);
        ShowControls();
    }

    private void SyncVideo()
    {
        if (_closing)
        {
            return;
        }

        bool visible = AppWindow.IsVisible && AppWindow.Presenter is not OverlappedPresenter { State: OverlappedPresenterState.Minimized };
        (int x, int y, int w, int h) = VideoSurface.ClientRect(_hwnd);
        _video.Place(x, y, w, h, visible);
    }

    private async void OnClosed(object sender, WindowEventArgs args)
    {
        // WinUI can raise Closed a second time (for example when the main window closes and takes this one with it).
        // Shutting mpv and the video window down twice is unsafe, so only the first one counts.
        if (_closing)
        {
            Diagnostics.Log("Player: closed again (ignored)");
            return;
        }

        _closing = true;
        _hideTimer.Stop();
        UnhookOwner();
        Diagnostics.Log("Player: closing");

        // Cut this window loose from the video surface now, while it still exists, so that destroying the
        // surface later cannot make Windows tear this (already closing) WinUI window down a second time.
        _video.Release();
        _media?.Dispose();
        try
        {
            await ViewModel.DisposeAsync();
        }
#pragma warning disable CA1031 // Closing must always release mpv and the video window.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            Diagnostics.Log("Player: stop failed: " + ex);
        }

        // mpv must stop drawing before its window goes away.
        _mpv?.Dispose();
        _mpv = null;
        _video.Dispose();

        // Only now, with mpv and the video window gone, put the display back (refresh rate, HDR).
        ViewModel.RestoreDisplay();
        AppDomain.CurrentDomain.ProcessExit -= OnProcessExit;
        Diagnostics.Log("Player: closed");
    }

    /// <summary>Stops following the main window. Runs before any await in <see cref="OnClosed"/>, while it still exists.</summary>
    private void UnhookOwner() => _owner.AppWindow.Changed -= OnOwnerChanged;

    /// <summary>
    /// If Veyra exits before the close above finishes (the main window closed with the player open), still put
    /// the display back: Windows drops a temporary refresh rate with the process, but not the HDR switch.
    /// </summary>
    private void OnProcessExit(object? sender, EventArgs e) => ViewModel.RestoreDisplay();

    // ---- controls visibility ----

    private void ShowControls()
    {
        Controls.Opacity = 1;
        Controls.IsHitTestVisible = true;
        _hideTimer.Stop();
        _hideTimer.Start();
    }

    private void HideControls()
    {
        _hideTimer.Stop();
        if (ViewModel.IsPaused || ViewModel.IsInfoVisible || _scrubbing || Preview.Visibility == Visibility.Visible)
        {
            return;
        }

        Controls.Opacity = 0;
        Controls.IsHitTestVisible = false;
        VideoSurface.HideCursorUntilMove();
    }

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e) => ShowControls();

    private void OnSurfaceTapped(object sender, TappedRoutedEventArgs e)
    {
        if (ReferenceEquals(e.OriginalSource, Surface) || ReferenceEquals(e.OriginalSource, Controls))
        {
            ViewModel.TogglePauseCommand.Execute(null);
            ShowControls();
        }
    }

    private void OnSurfaceDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (ReferenceEquals(e.OriginalSource, Surface) || ReferenceEquals(e.OriginalSource, Controls))
        {
            ViewModel.TogglePauseCommand.Execute(null);
            ToggleFullScreen();
        }
    }

    // ---- keyboard ----

    private async void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        ShowControls();
        bool handled = true;
        switch (e.Key)
        {
            case VirtualKey.Space or VirtualKey.K or (VirtualKey)0xB3: // media play/pause
                if (e.Key == (VirtualKey)0xB3)
                {
                    _media?.NoteLocalMediaKey();
                }

                ViewModel.TogglePauseCommand.Execute(null);
                break;
            case VirtualKey.Left or VirtualKey.J:
                await ViewModel.SeekByAsync(-App.Session.Preferences.SeekStepSeconds);
                break;
            case VirtualKey.Right or VirtualKey.L:
                await ViewModel.SeekByAsync(App.Session.Preferences.SeekStepSeconds * (e.Key == VirtualKey.L ? 3 : 1));
                break;
            case VirtualKey.Up:
                ViewModel.ChangeVolume(5);
                break;
            case VirtualKey.Down:
                ViewModel.ChangeVolume(-5);
                break;
            case VirtualKey.Z when Ctrl():
                ViewModel.AdjustAudioOffset(-0.1);
                break;
            case VirtualKey.X when Ctrl():
                ViewModel.AdjustAudioOffset(0.1);
                break;
            case VirtualKey.Z when Shift():
                ViewModel.AdjustSubtitleOffset(0);
                break;
            case VirtualKey.Z:
                ViewModel.AdjustSubtitleOffset(-0.1);
                break;
            case VirtualKey.X:
                ViewModel.AdjustSubtitleOffset(0.1);
                break;
            case VirtualKey.M:
                ViewModel.ToggleMuteCommand.Execute(null);
                break;
            case VirtualKey.F or VirtualKey.F11:
                ToggleFullScreen();
                break;
            case VirtualKey.I:
                ViewModel.ToggleInfoCommand.Execute(null);
                break;
            case VirtualKey.S:
                ViewModel.SkipSegmentCommand.Execute(null);
                break;
            case VirtualKey.N or (VirtualKey)0xB0: // media next track
                if (e.Key == (VirtualKey)0xB0)
                {
                    _media?.NoteLocalMediaKey();
                }

                ViewModel.PlayNextCommand.Execute(null);
                break;
            case VirtualKey.Home:
                await ViewModel.SeekToFractionAsync(0);
                break;
            case var digit when digit >= VirtualKey.Number0 && digit <= VirtualKey.Number9:
                await ViewModel.SeekToFractionAsync((digit - VirtualKey.Number0) / 10.0);
                break;
            case VirtualKey.Escape:
                if (AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen)
                {
                    ToggleFullScreen();
                }
                else
                {
                    ViewModel.CloseCommand.Execute(null);
                }

                break;
            case VirtualKey.Back or (VirtualKey)0xB2: // media stop
                ViewModel.CloseCommand.Execute(null);
                break;
            default:
                handled = false;
                break;
        }

        e.Handled = handled;
    }

    private static bool Ctrl() =>
        Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

    private static bool Shift() =>
        Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

    private void OnFullScreenClick(object sender, RoutedEventArgs e) => ToggleFullScreen();

    private void ToggleFullScreen()
    {
        bool full = AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen;
        if (full)
        {
            // Back into the app window.
            AppWindow.SetPresenter(_docked);
            Dock();
        }
        else
        {
            AppWindow.SetPresenter(AppWindowPresenterKind.FullScreen);
        }

        FullScreenButton.Content = full ? "\uE740" : "\uE73F";
        SyncVideo();
    }

    // ---- seek bar ----

    private double FractionAt(PointerRoutedEventArgs e) =>
        SeekArea.ActualWidth <= 0 ? 0 : Math.Clamp(e.GetCurrentPoint(SeekArea).Position.X / SeekArea.ActualWidth, 0, 1);

    private void OnSeekHover(object sender, PointerRoutedEventArgs e)
    {
        ShowControls();
        double fraction = FractionAt(e);
        ShowPreview(fraction);
        if (_scrubbing)
        {
            PlaceThumb(fraction);
        }
    }

    private void OnSeekExit(object sender, PointerRoutedEventArgs e)
    {
        if (!_scrubbing)
        {
            Preview.Visibility = Visibility.Collapsed;
        }
    }

    private void OnSeekPressed(object sender, PointerRoutedEventArgs e)
    {
        _scrubbing = SeekArea.CapturePointer(e.Pointer);
        ViewModel.BeginScrub();
        PlaceThumb(FractionAt(e));
    }

    private async void OnSeekReleased(object sender, PointerRoutedEventArgs e)
    {
        double fraction = FractionAt(e);
        _scrubbing = false;
        SeekArea.ReleasePointerCapture(e.Pointer);
        Preview.Visibility = Visibility.Collapsed;
        await ViewModel.EndScrubAsync(fraction * ViewModel.Duration);
    }

    private void OnSeekCaptureLost(object sender, PointerRoutedEventArgs e) => _scrubbing = false;

    private void PlaceThumb(double fraction)
    {
        double x = (SeekArea.ActualWidth * Math.Clamp(fraction, 0, 1)) - (Thumb.Width / 2);
        Thumb.Margin = new Thickness(Math.Max(-Thumb.Width / 2, x), 0, 0, 0);
    }

    private void ShowPreview(double fraction)
    {
        double seconds = fraction * ViewModel.Duration;
        PreviewTime.Text = Format.Duration(seconds);
        PreviewChapter.Text = ViewModel.ChapterAt(seconds);
        PreviewChapter.Visibility = PreviewChapter.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        if (ViewModel.PreviewAt(seconds) is { } frame)
        {
            PreviewCanvas.Visibility = Visibility.Visible;
            PreviewCanvas.Width = frame.Tile.Width;
            PreviewCanvas.Height = frame.Tile.Height;
            PreviewClip.Rect = new Windows.Foundation.Rect(0, 0, frame.Tile.Width, frame.Tile.Height);
            if (_previewSheet != frame.Sheet.AbsoluteUri)
            {
                _previewSheet = frame.Sheet.AbsoluteUri;
                PreviewImage.Source = new BitmapImage(frame.Sheet);
            }

            Canvas.SetLeft(PreviewImage, -frame.Tile.X);
            Canvas.SetTop(PreviewImage, -frame.Tile.Y);
        }
        else
        {
            PreviewCanvas.Visibility = Visibility.Collapsed;
        }

        Preview.Visibility = Visibility.Visible;
        Preview.UpdateLayout();
        Windows.Foundation.Point origin = SeekArea.TransformToVisual(Surface).TransformPoint(new Windows.Foundation.Point(0, 0));
        double width = Preview.ActualWidth;
        double left = Math.Clamp(origin.X + (fraction * SeekArea.ActualWidth) - (width / 2), 12, Surface.ActualWidth - width - 12);
        Preview.Margin = new Thickness(left, 0, 0, Surface.ActualHeight - origin.Y + 10);
    }

    private void DrawChapterTicks()
    {
        ChapterTicks.Children.Clear();
        foreach (ChapterMark chapter in ViewModel.Chapters)
        {
            var tick = new Rectangle { Width = 2, Height = 4, Fill = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Black) };
            Canvas.SetLeft(tick, chapter.Fraction * SeekArea.ActualWidth);
            Canvas.SetTop(tick, (SeekArea.ActualHeight - 4) / 2);
            ChapterTicks.Children.Add(tick);
        }
    }

    // ---- menus ----

    private void OnSubtitlesClick(object sender, RoutedEventArgs e)
    {
        var menu = new MenuFlyout { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.TopEdgeAlignedRight };
        var groups = new Dictionary<string, MenuFlyoutSubItem>();
        foreach (TrackOption option in ViewModel.SubtitleOptions)
        {
            var item = TrackItem(option, ViewModel.SelectSubtitleCommand);
            if (option.Group is null)
            {
                menu.Items.Add(item);
                continue;
            }

            if (!groups.TryGetValue(option.Group, out MenuFlyoutSubItem? sub))
            {
                sub = new MenuFlyoutSubItem();
                groups[option.Group] = sub;
                menu.Items.Add(sub);
            }

            sub.Items.Add(item);
        }

        foreach ((string name, MenuFlyoutSubItem sub) in groups)
        {
            bool playing = ViewModel.SubtitleOptions.Any(o => o.Group == name && o.IsSelected);
            sub.Text = $"{name} ({sub.Items.Count}){(playing ? "  ✓" : string.Empty)}";
        }

        menu.Items.Add(new MenuFlyoutSeparator());
        SubtitleStyle style = ViewModel.SubtitleStyle;
        SubtitleStyleSupport support = ViewModel.SubtitleStyleSupport;
        if (support.Note is { } note)
        {
            menu.Items.Add(new MenuFlyoutItem { Text = note, IsEnabled = false });
        }

        MenuFlyoutSubItem size = Choices("Size", SubtitleStyle.Sizes.Select(x => (x.Label, x.Percent == style.SizePercent,
            (Action)(() => ViewModel.SetSubtitleStyle(ViewModel.SubtitleStyle with { SizePercent = x.Percent })))));
        MenuFlyoutSubItem colour = Choices("Colour", SubtitleStyle.Colors.Select(x => (x.Label, x.Color == style.Color,
            (Action)(() => ViewModel.SetSubtitleStyle(ViewModel.SubtitleStyle with { Color = x.Color })))));
        MenuFlyoutSubItem background = Choices("Background", SubtitleStyle.Backgrounds.Select(x => (x.Label, x.Value == style.Background,
            (Action)(() => ViewModel.SetSubtitleStyle(ViewModel.SubtitleStyle with { Background = x.Value })))));
        size.IsEnabled = support.Size;
        colour.IsEnabled = support.Look;
        background.IsEnabled = support.Look;
        menu.Items.Add(size);
        menu.Items.Add(colour);
        menu.Items.Add(background);
        menu.Items.Add(SyncMenu("Sync", ViewModel.SubtitleOffset, ViewModel.AdjustSubtitleOffset, "Z", "X", "Shift+Z"));
        Show(menu, (FrameworkElement)sender);
    }

    private static ToggleMenuFlyoutItem TrackItem(TrackOption option, System.Windows.Input.ICommand command)
    {
        var item = CheckItem(option.Detail is null ? option.Label : $"{option.Label}    {option.Detail}", option.IsSelected);
        item.Click += (_, _) => command.Execute(option);
        return item;
    }

    // A ticked menu entry. Not RadioMenuFlyoutItem: with it the playing track showed no tick in
    // hands-on testing (its groups are app-wide and checks set while building the menu didn't
    // survive). Each menu is rebuilt on open, so a plain toggle item is enough.
    private static ToggleMenuFlyoutItem CheckItem(string text, bool isChecked) =>
        new() { Text = text, IsChecked = isChecked };

    private void OnAudioClick(object sender, RoutedEventArgs e)
    {
        MenuFlyout menu = BuildMenu(("Audio", ViewModel.AudioOptions, ViewModel.SelectAudioCommand));
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(SyncMenu("Audio sync", ViewModel.AudioOffset, ViewModel.AdjustAudioOffset, "Ctrl+Z", "Ctrl+X", null));
        Show(menu, (FrameworkElement)sender);
    }

    private static MenuFlyoutSubItem Choices(string title, IEnumerable<(string Label, bool Selected, Action Apply)> items)
    {
        var sub = new MenuFlyoutSubItem { Text = title };
        foreach ((string label, bool selected, Action apply) in items)
        {
            var item = CheckItem(label, selected);
            item.Click += (_, _) => apply();
            sub.Items.Add(item);
        }

        return sub;
    }

    private static MenuFlyoutSubItem SyncMenu(string title, double current, Action<double> adjust, string earlierKey, string laterKey, string? resetKey)
    {
        var sub = new MenuFlyoutSubItem { Text = $"{title}  ({current:+0.0;-0.0;0.0} s)" };
        var earlier = new MenuFlyoutItem { Text = $"Earlier by 0.1 s    {earlierKey}" };
        earlier.Click += (_, _) => adjust(-0.1);
        var later = new MenuFlyoutItem { Text = $"Later by 0.1 s    {laterKey}" };
        later.Click += (_, _) => adjust(0.1);
        var earlierBig = new MenuFlyoutItem { Text = "Earlier by 1 s" };
        earlierBig.Click += (_, _) => adjust(-1);
        var laterBig = new MenuFlyoutItem { Text = "Later by 1 s" };
        laterBig.Click += (_, _) => adjust(1);
        var reset = new MenuFlyoutItem { Text = resetKey is null ? "Reset" : $"Reset    {resetKey}" };
        reset.Click += (_, _) => adjust(0);
        sub.Items.Add(earlier);
        sub.Items.Add(later);
        sub.Items.Add(earlierBig);
        sub.Items.Add(laterBig);
        sub.Items.Add(new MenuFlyoutSeparator());
        sub.Items.Add(reset);
        return sub;
    }

    private void OnSettingsClick(object sender, RoutedEventArgs e) =>
        ShowMenu((FrameworkElement)sender,
            ("Quality", ViewModel.QualityOptions, ViewModel.SelectQualityCommand),
            ("Speed", ViewModel.SpeedOptions, ViewModel.SelectSpeedCommand));

    private void ShowMenu(FrameworkElement anchor, params (string Title, IEnumerable<TrackOption> Options, System.Windows.Input.ICommand Command)[] groups) =>
        Show(BuildMenu(groups), anchor);

    private void Show(MenuFlyout menu, FrameworkElement anchor)
    {
        _hideTimer.Stop();
        menu.Closed += (_, _) => ShowControls();
        menu.ShowAt(anchor);
    }

    private static MenuFlyout BuildMenu(params (string Title, IEnumerable<TrackOption> Options, System.Windows.Input.ICommand Command)[] groups)
    {
        var menu = new MenuFlyout { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.TopEdgeAlignedRight };
        foreach ((string title, IEnumerable<TrackOption> options, System.Windows.Input.ICommand command) in groups)
        {
            if (menu.Items.Count > 0)
            {
                menu.Items.Add(new MenuFlyoutSeparator());
            }

            var sub = new MenuFlyoutSubItem { Text = title };
            var target = groups.Length > 1 ? (IList<MenuFlyoutItemBase>)sub.Items : menu.Items;
            foreach (TrackOption option in options)
            {
                target.Add(TrackItem(option, command));
            }

            if (groups.Length > 1)
            {
                menu.Items.Add(sub);
            }
        }

        return menu;
    }
}
