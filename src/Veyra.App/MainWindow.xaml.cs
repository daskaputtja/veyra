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
        AppWindow.Closing += (_, _) => SaveBounds();
        Closed += (_, _) =>
        {
            // Close the player first so it stops cleanly (progress saved, mpv shut down) before the app exits.
            _closed = true;
            _player?.Close();
            _player = null;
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

    /// <summary>Re-reads the page in view (after a card action changed its data).</summary>
    public void RefreshCurrentPage() => Shell?.RefreshCurrent();

    /// <summary>Re-reads the inbox badge and request availability.</summary>
    public void RefreshStatus() => _ = Shell?.ViewModel.RefreshStatusAsync();

    private bool _closed;

    private void OpenPlayer(PlayerRoute route)
    {
        _player?.Close();
        _player = new PlayerWindow(route, this);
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

            Activate();
            Shell?.RefreshCurrent();
        };
        _player.Activate();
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
