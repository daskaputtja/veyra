using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Veyra.App.Platform;
using Veyra.Presentation.Services;
using Veyra.Presentation.ViewModels;

namespace Veyra.App.Views;

public sealed partial class HistoryPage : Page
{
    public HistoryPage()
    {
        ViewModel = new HistoryViewModel(App.Session, App.MainWindow);
        InitializeComponent();
        Scrolling.LoadMoreNearEnd(List, () => ViewModel.LoadMoreCommand.Execute(null));
    }

    public HistoryViewModel ViewModel { get; }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        var route = e.Parameter as HistoryRoute;
        await ViewModel.LoadAsync(route?.ContentId, route?.Title);
    }

    private void OnItemClick(object sender, ItemClickEventArgs e) => ViewModel.OpenCommand.Execute(e.ClickedItem as HistoryRow);
}
