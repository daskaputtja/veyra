using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Veyra.Presentation.Services;
using Veyra.Presentation.ViewModels;

namespace Veyra.App.Views;

public sealed partial class RequestsPage : Page
{
    public RequestsPage()
    {
        ViewModel = new RequestsViewModel(App.Session, App.MainWindow);
        InitializeComponent();
    }

    public RequestsViewModel ViewModel { get; }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        await ViewModel.LoadAsync((e.Parameter as RequestsRoute)?.Query);
    }

    private void OnTabChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (sender.SelectedItem?.Tag is string tab)
        {
            ViewModel.Tab = tab;
        }
    }

    private void OnCardClick(object sender, ItemClickEventArgs e) => ViewModel.SelectCommand.Execute(e.ClickedItem as RequestCard);

    private void OnMyRequestClick(object sender, ItemClickEventArgs e) => ViewModel.OpenRequestCommand.Execute(e.ClickedItem as MyRequestRow);

    private void OnCancelRequest(object sender, RoutedEventArgs e) => ViewModel.CancelCommand.Execute((sender as FrameworkElement)?.Tag as MyRequestRow);
}
