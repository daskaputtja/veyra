using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Veyra.App.Platform;
using Veyra.Presentation.ViewModels;

namespace Veyra.App.Views;

public sealed partial class NotificationsPage : Page
{
    public NotificationsPage()
    {
        ViewModel = new NotificationsViewModel(App.Session, App.MainWindow);
        ViewModel.UnreadChanged += (_, _) => App.MainWindow.RefreshStatus();
        InitializeComponent();
        Scrolling.LoadMoreNearEnd(List, () => ViewModel.LoadMoreCommand.Execute(null));
    }

    public NotificationsViewModel ViewModel { get; }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        await ViewModel.LoadAsync();
    }

    private void OnItemClick(object sender, ItemClickEventArgs e) => ViewModel.OpenCommand.Execute(e.ClickedItem as NotificationRow);
}
