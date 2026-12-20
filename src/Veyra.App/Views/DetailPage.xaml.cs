using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Navigation;
using Veyra.Presentation.Services;
using Veyra.Presentation.ViewModels;

namespace Veyra.App.Views;

public sealed partial class DetailPage : Page, IRefreshable
{
    private DetailRoute? _route;

    public DetailPage()
    {
        ViewModel = new DetailViewModel(App.Session, App.MainWindow) { Party = App.Party };
        InitializeComponent();
        ViewModel.Cast.CollectionChanged += (_, _) => Bindings.Update();
        ViewModel.Similar.CollectionChanged += (_, _) => Bindings.Update();
    }

    public DetailViewModel ViewModel { get; }

    public bool HasCast => ViewModel.Cast.Count > 0;

    public bool HasSimilar => ViewModel.Similar.Count > 0;

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        if (e.Parameter is DetailRoute route)
        {
            _route = route;
            await ViewModel.LoadAsync(route.ContentId, route.LibraryId);
        }
    }

    public void Refresh()
    {
        if (_route is { } route)
        {
            _ = ViewModel.LoadAsync(route.ContentId, route.LibraryId);
        }
    }

    private void OnEpisodeClick(object sender, ItemClickEventArgs e) => ViewModel.PlayEpisodeCommand.Execute(e.ClickedItem as EpisodeRow);

    private void OnPersonClick(object sender, ItemClickEventArgs e) => ViewModel.OpenPersonCommand.Execute(e.ClickedItem as PersonCard);

    private void OnSimilarClick(object sender, ItemClickEventArgs e) => ViewModel.OpenSimilarCommand.Execute(e.ClickedItem as MediaCard);

    private void OnEpisodeContextRequested(UIElement sender, ContextRequestedEventArgs args)
    {
        if ((args.OriginalSource as FrameworkElement)?.DataContext is not EpisodeRow row)
        {
            return;
        }

        var menu = new MenuFlyout();
        var play = new MenuFlyoutItem { Text = "Play", Icon = new FontIcon { Glyph = "\uF5B0" } };
        play.Click += (_, _) => ViewModel.PlayEpisodeCommand.Execute(row);
        var details = new MenuFlyoutItem { Text = "Episode details", Icon = new FontIcon { Glyph = "\uE946" } };
        details.Click += (_, _) => ViewModel.OpenEpisodeCommand.Execute(row);
        var watched = new MenuFlyoutItem { Text = row.IsWatched ? "Mark as unwatched" : "Mark as watched", Icon = new FontIcon { Glyph = "\uE73E" } };
        watched.Click += (_, _) => ViewModel.ToggleEpisodePlayedCommand.Execute(row);
        menu.Items.Add(play);
        menu.Items.Add(details);
        menu.Items.Add(watched);
        if (args.TryGetPosition(sender, out Windows.Foundation.Point point))
        {
            menu.ShowAt(sender, point);
        }

        args.Handled = true;
    }
}
