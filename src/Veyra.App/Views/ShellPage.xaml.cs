using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Navigation;
using Veyra.Presentation.Services;
using Veyra.Presentation.ViewModels;

namespace Veyra.App.Views;

/// <summary>Signed-in window content: sidebar plus a frame for the pages.</summary>
public sealed partial class ShellPage : Page
{
    private readonly List<NavigationViewItem> _libraryItems = [];

    public ShellPage()
    {
        ViewModel = new ShellViewModel(App.Session, App.MainWindow);
        InitializeComponent();
    }

    public ShellViewModel ViewModel { get; }

    private readonly DispatcherTimer _statusTimer = new() { Interval = TimeSpan.FromMinutes(2) };

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        ViewModel.Load();
        _ = ViewModel.RefreshStatusAsync();
        _statusTimer.Tick += (_, _) => _ = ViewModel.RefreshStatusAsync();
        _statusTimer.Start();
        Unloaded += (_, _) => _statusTimer.Stop();
        BuildLibraryItems();
        Navigate(new HomeRoute());
    }

    public void Navigate(Route route)
    {
        (Type page, object? parameter) = route switch
        {
            HomeRoute => (typeof(HomePage), (object?)null),
            LibraryRoute l => (typeof(LibraryPage), l.LibraryId),
            DetailRoute d => (typeof(DetailPage), d),
            PersonRoute p => (typeof(PersonPage), p.PersonId),
            SearchRoute s => (typeof(SearchPage), s.Query),
            SettingsRoute => (typeof(SettingsPage), null),
            ForYouRoute => (typeof(ForYouPage), null),
            FavoritesRoute => (typeof(SavedListPage), "favorites"),
            WatchlistRoute => (typeof(SavedListPage), "watchlist"),
            MyCollectionsRoute => (typeof(MyCollectionsPage), null),
            CalendarRoute => (typeof(CalendarPage), null),
            NotificationsRoute => (typeof(NotificationsPage), null),
            RequestsRoute r => (typeof(RequestsPage), r),
            HistoryRoute h => (typeof(HistoryPage), h),
            WatchPartyRoute => (typeof(WatchPartyPage), null),
            CollectionRoute c => (typeof(CollectionPage), c),
            _ => (typeof(HomePage), null),
        };

        if (route is SearchRoute && ContentFrame.Content is SearchPage search)
        {
            search.SetQuery(((SearchRoute)route).Query);
            return;
        }

        ContentFrame.Navigate(page, parameter, new SlideNavigationTransitionInfo { Effect = SlideNavigationTransitionEffect.FromRight });
    }

    public void GoBack()
    {
        if (ContentFrame.CanGoBack)
        {
            ContentFrame.GoBack();
        }
    }

    /// <summary>Re-reads the current page (after the player closes, progress changed).</summary>
    public void RefreshCurrent()
    {
        if (ContentFrame.Content is IRefreshable page)
        {
            page.Refresh();
        }
    }

    private void BuildLibraryItems()
    {
        foreach (NavigationViewItem item in _libraryItems)
        {
            Nav.MenuItems.Remove(item);
        }

        _libraryItems.Clear();
        int index = Nav.MenuItems.IndexOf(LibrariesHeader) + 1;
        foreach (LibraryNavItem library in ViewModel.Libraries)
        {
            var item = new NavigationViewItem
            {
                Content = library.Name,
                Tag = "library:" + library.Id,
                Icon = new FontIcon { Glyph = library.Glyph },
            };
            Nav.MenuItems.Insert(index++, item);
            _libraryItems.Add(item);
        }

        LibrariesHeader.Visibility = _libraryItems.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnItemInvoked(NavigationView sender, NavigationViewItemInvokedEventArgs args)
    {
        if (args.IsSettingsInvoked)
        {
            Navigate(new SettingsRoute());
            return;
        }

        if (args.InvokedItemContainer is not NavigationViewItem item || item.Tag is not string tag)
        {
            return;
        }

        switch (tag)
        {
            case "home":
                Navigate(new HomeRoute());
                break;
            case "search":
                Navigate(new SearchRoute());
                break;
            case "foryou":
                Navigate(new ForYouRoute());
                break;
            case "requests":
                Navigate(new RequestsRoute());
                break;
            case "calendar":
                Navigate(new CalendarRoute());
                break;
            case "notifications":
                Navigate(new NotificationsRoute());
                break;
            case "favorites":
                Navigate(new FavoritesRoute());
                break;
            case "watchlist":
                Navigate(new WatchlistRoute());
                break;
            case "collections":
                Navigate(new MyCollectionsRoute());
                break;
            case "history":
                Navigate(new HistoryRoute());
                break;
            case "party":
                Navigate(new WatchPartyRoute());
                break;
            case "profile":
                FlyoutBase.ShowAttachedFlyout(item);
                break;
            default:
                if (tag.StartsWith("library:", StringComparison.Ordinal))
                {
                    Navigate(new LibraryRoute(tag["library:".Length..]));
                }

                break;
        }
    }

    private void OnBackRequested(NavigationView sender, NavigationViewBackRequestedEventArgs args) => GoBack();

    /// <summary>Keeps the sidebar highlight on the section the page belongs to.</summary>
    private void OnNavigated(object sender, NavigationEventArgs e)
    {
        string? tag = e.SourcePageType == typeof(HomePage) ? "home"
            : e.SourcePageType == typeof(SearchPage) ? "search"
            : e.SourcePageType == typeof(ForYouPage) ? "foryou"
            : e.SourcePageType == typeof(RequestsPage) ? "requests"
            : e.SourcePageType == typeof(CalendarPage) ? "calendar"
            : e.SourcePageType == typeof(NotificationsPage) ? "notifications"
            : e.SourcePageType == typeof(SavedListPage) ? (e.Parameter as string == "watchlist" ? "watchlist" : "favorites")
            : e.SourcePageType == typeof(MyCollectionsPage) ? "collections"
            : e.SourcePageType == typeof(WatchPartyPage) ? "party"
            : e.SourcePageType == typeof(HistoryPage) && e.Parameter is null ? "history"
            : e.SourcePageType == typeof(LibraryPage) ? "library:" + e.Parameter
            : null;
        if (e.SourcePageType == typeof(SettingsPage))
        {
            Nav.SelectedItem = Nav.SettingsItem;
            return;
        }

        if (tag is null)
        {
            return;
        }

        Nav.SelectedItem = Nav.MenuItems.OfType<NavigationViewItem>().FirstOrDefault(i => (i.Tag as string) == tag);
    }

    private async void OnOpenWebAdmin(object sender, RoutedEventArgs e)
    {
        if (ViewModel.WebAdminUri is { } uri)
        {
            await Windows.System.Launcher.LaunchUriAsync(uri);
        }
    }
}

/// <summary>Pages that can re-read their data on demand.</summary>
public interface IRefreshable
{
    void Refresh();
}
