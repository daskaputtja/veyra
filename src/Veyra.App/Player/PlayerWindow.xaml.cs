using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using Veyra.App.Platform;
using Veyra.Core.Playback;
using Veyra.Mpv;
using Veyra.Presentation.ViewModels;
using Windows.System;
using WinRT.Interop;

namespace Veyra.App.Player;

/// <summary>
/// The player: a transparent WinUI window holding the controls, owned by a native
/// <see cref="VideoSurface"/> that mpv renders into. The surface follows this window's client area.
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
    private string? _previewSheet;

    public PlayerWindow(PlayRequest request, MainWindow owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ViewModel = new PlayerViewModel(App.Session, owner, owner.UiThread, App.Device);
        InitializeComponent();
        _hwnd = WindowNative.GetWindowHandle(this);

        SystemBackdrop = new WinUIEx.TransparentTintBackdrop();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(DragRegion);
        AppWindow.SetIcon(System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "Veyra.ico"));
        AppWindow.TitleBar.ButtonBackgroundColor = Microsoft.UI.Colors.Transparent;
        AppWindow.TitleBar.ButtonInactiveBackgroundColor = Microsoft.UI.Colors.Transparent;

        // Open over the main window, same size and place.
        AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(owner.AppWindow.Position.X, owner.AppWindow.Position.Y,
            owner.AppWindow.Size.Width, owner.AppWindow.Size.Height));
        _video.Own(_hwnd);
        AppWindow.Changed += (_, args) =>
        {
            if (args.DidPositionChange || args.DidSizeChange || args.DidPresenterChange || args.DidVisibilityChange)
            {
                SyncVideo();
            }
        };
        Activated += (_, _) => SyncVideo();
        Closed += OnClosed;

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
        _ = StartAsync(request);
    }

    public PlayerViewModel ViewModel { get; }

    private async Task StartAsync(PlayRequest request)
    {
        try
        {
            _mpv = MpvPlayer.Create(ViewModel.CreatePlayerOptions(_video.Handle));
            _mpv.Log += (_, e) => Diagnostics.Log($"mpv[{e.Level}] {e.Prefix}: {e.Text}");
            await ViewModel.StartAsync(_mpv, request);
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
        _closing = true;
        _hideTimer.Stop();
        await ViewModel.DisposeAsync();
        _mpv?.Dispose();
        _video.Dispose();
    }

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
        if (ViewModel.IsPaused || _scrubbing || Preview.Visibility == Visibility.Visible)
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

    private void OnFullScreenClick(object sender, RoutedEventArgs e) => ToggleFullScreen();

    private void ToggleFullScreen()
    {
        bool full = AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen;
        AppWindow.SetPresenter(full ? AppWindowPresenterKind.Overlapped : AppWindowPresenterKind.FullScreen);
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

    private void OnSubtitlesClick(object sender, RoutedEventArgs e) =>
        ShowMenu((FrameworkElement)sender, ("Subtitles", ViewModel.SubtitleOptions, ViewModel.SelectSubtitleCommand));

    private void OnAudioClick(object sender, RoutedEventArgs e) =>
        ShowMenu((FrameworkElement)sender, ("Audio", ViewModel.AudioOptions, ViewModel.SelectAudioCommand));

    private void OnSettingsClick(object sender, RoutedEventArgs e) =>
        ShowMenu((FrameworkElement)sender,
            ("Quality", ViewModel.QualityOptions, ViewModel.SelectQualityCommand),
            ("Speed", ViewModel.SpeedOptions, ViewModel.SelectSpeedCommand));

    private void ShowMenu(FrameworkElement anchor, params (string Title, IEnumerable<TrackOption> Options, System.Windows.Input.ICommand Command)[] groups)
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
                var item = new RadioMenuFlyoutItem
                {
                    Text = option.Detail is null ? option.Label : $"{option.Label}    {option.Detail}",
                    IsChecked = option.IsSelected,
                    GroupName = title,
                };
                item.Click += (_, _) => command.Execute(option);
                target.Add(item);
            }

            if (groups.Length > 1)
            {
                menu.Items.Add(sub);
            }
        }

        _hideTimer.Stop();
        menu.Closed += (_, _) => ShowControls();
        menu.ShowAt(anchor);
    }
}
