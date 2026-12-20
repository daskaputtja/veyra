using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Veyra.App.Platform;
using Veyra.Presentation.ViewModels;

namespace Veyra.App.Views;

/// <summary>Favorites or Watchlist (navigation parameter "watchlist" picks the watchlist).</summary>
public sealed partial class SavedListPage : Page, IRefreshable
{
    public SavedListPage() => InitializeComponent();

    public SavedListViewModel ViewModel { get; private set; } = new(App.Session, App.MainWindow, watchlist: false);

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        ViewModel = new SavedListViewModel(App.Session, App.MainWindow, watchlist: e.Parameter as string == "watchlist");
        Bindings.Update();
        Scrolling.LoadMoreNearEnd(ItemsGrid, () => ViewModel.LoadMoreCommand.Execute(null));
        await ViewModel.LoadAsync();
    }

    public void Refresh() => _ = ViewModel.LoadAsync();

    private void OnItemClick(object sender, ItemClickEventArgs e) => ViewModel.OpenCommand.Execute(e.ClickedItem as MediaCard);
}
