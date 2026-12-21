using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;
using Veyra.App.Platform;
using Veyra.App.Player;
using Veyra.App.Views;
using Veyra.Presentation.Services;

namespace Veyra.App;

/// <summary>The app window. Implements navigation: onboarding, the signed-in shell, and the player window.</summary>
public sealed partial class MainWindow : Window, INavigator
{
    private PlayerWindow? _player;

    public MainWindow()
    {
        InitializeComponent();
        UiThread = new UiDispatcher(DispatcherQueue);
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "Veyra.ico"));
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
        AppWindow.TitleBar.ButtonBackgroundColor = Microsoft.UI.Colors.Transparent;
        AppWindow.TitleBar.ButtonInactiveBackgroundColor = Microsoft.UI.Colors.Transparent;
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = 960;
            presenter.PreferredMinimumHeight = 600;
        }

        RestoreBounds();
        Activated += OnActivated;
        AppWindow.Closing += (_, _) => SaveBounds();
        Closed += (_, _) =>
        {
            // Close the player first so it stops cleanly (progress saved, mpv shut down) before the app exits.
            _closed = true;
            _player?.Close();
            _player = null;
            _taskbar?.Dispose();
            _taskbar = null;
        };
        Session.SignedOut += (_, _) => UiThread.Post(ShowOnboarding);
        Session.ProfileLocked += (_, _) => UiThread.Post(ShowOnboarding);
        App.Updates.Changed += (_, _) => UiThread.Post(() =>
        {
            if (App.Updates.State == UpdateState.ReadyToRestart)
            {
                UpdateBar.Message = $"Veyra {App.Updates.PendingVersion} has downloaded. Restart Veyra to install it.";
                UpdateBar.IsOpen = true;
            }
        });
    }

    private void OnRestartToUpdate(object sender, RoutedEventArgs e) => App.Updates.RestartToUpdate();

    private DispatcherTimer? _partyBarTimer;

    /// <summary>Shows party notices ("Sam joined") as a brief bar.</summary>
    public void HookParty() => App.Party.Notice += (_, text) =>
    {
        PartyBar.Message = text;
        PartyBar.IsOpen = true;
        _partyBarTimer?.Stop();
        _partyBarTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _partyBarTimer.Tick += (_, _) =>
        {
            _partyBarTimer.Stop();
            PartyBar.IsOpen = false;
        };
        _partyBarTimer.Start();
    };

    public UiDispatcher UiThread { get; }

    private static AppSession Session => App.Session;

    private ShellPage? Shell => RootFrame.Content as ShellPage;

    public void ShowOnboarding()
    {
        TitleSearch.Visibility = Visibility.Collapsed;
        ServerLabel.Text = string.Empty;
        RootFrame.Navigate(typeof(OnboardingPage), null, new DrillInNavigationTransitionInfo());
    }

    /// <summary>Called by onboarding once a profile is entered.</summary>
    public void ShowShell()
    {
        TitleSearch.Visibility = Visibility.Visible;
        ServerLabel.Text = Session.Server?.Name ?? string.Empty;
        RootFrame.Navigate(typeof(ShellPage), null, new DrillInNavigationTransitionInfo());
    }

    public void Navigate(Route route)
    {
        if (route is PlayerRoute player)
        {
            OpenPlayer(player);
            return;
        }

        Shell?.Navigate(route);
    }

    public void GoBack() => Shell?.GoBack();

    /// <summary>Whether the player covers the app.</summary>
    public bool IsPlayerOpen => _player is not null;

    /// <summary>Re-reads the page in view (after a card action changed its data).</summary>
    public void RefreshCurrentPage() => Shell?.RefreshCurrent();

    /// <summary>Re-reads the inbox badge and request availability.</summary>
    public void RefreshStatus() => _ = Shell?.ViewModel.RefreshStatusAsync();

    private bool _closed;
    private TaskbarButtons? _taskbar;
    private bool _taskbarTried;

    /// <summary>Play/Pause and Next in this window's taskbar thumbnail, set up with the first player (null if unavailable).</summary>
    internal TaskbarButtons? Taskbar
    {
        get
        {
            if (!_taskbarTried && !_closed)
            {
                _taskbarTried = true;
                _taskbar = TaskbarButtons.TryCreate(Handle);
            }

            return _taskbar;
        }
    }

    private void OpenPlayer(PlayerRoute route)
    {
        _player?.Close();
        _player = new PlayerWindow(route, this);

        // The player covers the app below the title bar; searching from there would only change the page hidden behind it.
        TitleSearch.Visibility = Visibility.Collapsed;
        _player.Closed += (sender, _) =>
        {
            if (ReferenceEquals(_player, sender))
            {
                _player = null;
            }

            // The main window may already be gone (closed while a player was open): never touch it then.
            if (_closed)
            {
                return;
            }

            if (_player is null)
            {
                TitleSearch.Visibility = Shell is null ? Visibility.Collapsed : Visibility.Visible;
            }

            Activate();
            Shell?.RefreshCurrent();
        };
        _player.Activate();
    }

    /// <summary>
    /// Screen rectangle, in physical pixels, that the player fills: the whole app below the title bar, so the
    /// title bar still moves, resizes, minimises and closes Veyra while something plays.
    /// </summary>
    internal Windows.Graphics.RectInt32 PlayerArea()
    {
        (int x, int y, int width, int height) = VideoSurface.ClientRect(Handle);
        double scale = Root.XamlRoot?.RasterizationScale ?? 1.0;
        int top = Math.Min(height - 1, (int)Math.Round(AppTitleBar.ActualHeight * scale));
        return new Windows.Graphics.RectInt32(x, y + top, Math.Max(1, width), Math.Max(1, height - top));
    }

    /// <summary>The native handle of this window.</summary>
    internal IntPtr Handle => WinRT.Interop.WindowNative.GetWindowHandle(this);

    /// <summary>
    /// Switching back to Veyra (Alt+Tab, the taskbar) activates this window; hand the keyboard to the player so
    /// Space, arrows and media keys keep working. Mouse activation is left alone so title bar drags aren't interrupted.
    /// </summary>
    private void OnActivated(object sender, WindowActivatedEventArgs args)
    {
        if (args.WindowActivationState == WindowActivationState.CodeActivated && _player is { IsDocked: true } player)
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                if (ReferenceEquals(_player, player) && !_closed)
                {
                    player.Activate();
                }
            });
        }
    }

    private void OnTitleSearchSubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args) =>
        Navigate(new SearchRoute(args.QueryText));

    private void OnTitleSearchTextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason == AutoSuggestionBoxTextChangeReason.UserInput && sender.Text.Length >= 2)
        {
            Navigate(new SearchRoute(sender.Text));
        }
    }

    private sealed record WindowBounds(int X, int Y, int Width, int Height, bool Maximized);

    private void RestoreBounds()
    {
        WindowBounds? saved = new JsonSettingsStore(AppPaths.Data).Read<WindowBounds>("window");
        if (saved is { Width: >= 960, Height: >= 600 })
        {
            AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(saved.X, saved.Y, saved.Width, saved.Height));
            if (saved.Maximized && AppWindow.Presenter is OverlappedPresenter p)
            {
                p.Maximize();
            }
        }
        else
        {
            AppWindow.Resize(new Windows.Graphics.SizeInt32(1440, 900));
        }
    }

    private void SaveBounds()
    {
        bool maximized = AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Maximized };
        new JsonSettingsStore(AppPaths.Data).Write("window",
            new WindowBounds(AppWindow.Position.X, AppWindow.Position.Y, AppWindow.Size.Width, AppWindow.Size.Height, maximized));
    }
}
