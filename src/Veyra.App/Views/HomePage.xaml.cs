using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Navigation;
using Veyra.Presentation.ViewModels;

namespace Veyra.App.Views;

public sealed partial class HomePage : Page, IRefreshable
{
    private readonly DispatcherTimer _heroTimer = new() { Interval = TimeSpan.FromSeconds(8) };
    private MediaCard? _menuCard;

    public HomePage()
    {
        ViewModel = new HomeViewModel(App.Session, App.MainWindow);
        InitializeComponent();
        NavigationCacheMode = NavigationCacheMode.Enabled;
        _heroTimer.Tick += (_, _) => AdvanceHero();
        Hero.PointerEntered += (_, _) => _heroTimer.Stop();
        Hero.PointerExited += (_, _) => _heroTimer.Start();
        Unloaded += (_, _) => _heroTimer.Stop();
    }

    public HomeViewModel ViewModel { get; }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        App.Session.Live.HomeChanged += OnHomeChanged;
        _heroTimer.Start();
        if (ViewModel.Rows.Count == 0 && ViewModel.Hero.Count == 0)
        {
            await ViewModel.LoadAsync();
        }
        else if (e.NavigationMode == NavigationMode.Back || ViewModel.IsStale)
        {
            // Something changed while another page was showing: catch up without blanking the page.
            await ViewModel.RefreshQuietlyAsync();
        }
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        App.Session.Live.HomeChanged -= OnHomeChanged;
        _heroTimer.Stop();
    }

    /// <summary>The server's data behind Home changed (background thread). Skipped under the player, which re-reads on close.</summary>
    private void OnHomeChanged(object? sender, EventArgs e) => DispatcherQueue.TryEnqueue(() =>
    {
        if (!App.MainWindow.IsPlayerOpen)
        {
            _ = ViewModel.RefreshQuietlyAsync();
        }
    });

    public void Refresh() => ViewModel.RefreshCommand.Execute(null);

    private void AdvanceHero()
    {
        if (ViewModel.Hero.Count < 2 || ViewModel.Featured is null)
        {
            return;
        }

        int next = (ViewModel.Hero.IndexOf(ViewModel.Featured) + 1) % ViewModel.Hero.Count;
        ViewModel.Featured = ViewModel.Hero[next];
    }

    private void OnHeroDot(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: MediaCard card })
        {
            ViewModel.Featured = card;
            _heroTimer.Stop();
            _heroTimer.Start();
        }
    }

    private void OnHeroPlay(object sender, RoutedEventArgs e) => ViewModel.PlayCommand.Execute(ViewModel.Featured);

    private void OnHeroInfo(object sender, RoutedEventArgs e) => ViewModel.OpenCommand.Execute(ViewModel.Featured);

    private void OnCardClick(object sender, ItemClickEventArgs e) => ViewModel.OpenCommand.Execute(e.ClickedItem as MediaCard);

    /// <summary>Continue Watching cards open the title (the series, for an episode); the hover play button resumes.</summary>
    private void OnLandscapeCardClick(object sender, ItemClickEventArgs e) => ViewModel.OpenTitleCommand.Execute(e.ClickedItem as MediaCard);

    private void OnContinueContextRequested(UIElement sender, ContextRequestedEventArgs args)
    {
        if ((args.OriginalSource as FrameworkElement)?.DataContext is not MediaCard card)
        {
            return;
        }

        _menuCard = card;
        var menu = new MenuFlyout();
        menu.Items.Add(Item("Play", "\uF5B0", OnMenuPlay));
        menu.Items.Add(Item(card.IsPlayed ? "Mark as unwatched" : "Mark as watched", "\uE73E", OnMenuMarkWatched));
        menu.Items.Add(Item("Remove from Continue Watching", "\uE711", OnMenuRemove));
        if (args.TryGetPosition(sender, out Windows.Foundation.Point point))
        {
            menu.ShowAt(sender, point);
        }
        else
        {
            menu.ShowAt((FrameworkElement)args.OriginalSource);
        }

        args.Handled = true;
    }

    private static MenuFlyoutItem Item(string text, string glyph, RoutedEventHandler handler)
    {
        var item = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph } };
        item.Click += handler;
        return item;
    }

    private void OnMenuPlay(object sender, RoutedEventArgs e) => ViewModel.PlayCommand.Execute(_menuCard);

    private void OnMenuMarkWatched(object sender, RoutedEventArgs e) => ViewModel.MarkPlayedCommand.Execute(_menuCard);

    private void OnMenuRemove(object sender, RoutedEventArgs e) => ViewModel.RemoveFromContinueWatchingCommand.Execute(_menuCard);
}
