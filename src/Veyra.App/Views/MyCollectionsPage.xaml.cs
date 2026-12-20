using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Veyra.Presentation.ViewModels;

namespace Veyra.App.Views;

public sealed partial class MyCollectionsPage : Page
{
    public MyCollectionsPage()
    {
        ViewModel = new MyCollectionsViewModel(App.Session, App.MainWindow);
        InitializeComponent();
    }

    public MyCollectionsViewModel ViewModel { get; }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        await ViewModel.LoadAsync();
    }

    private void OnItemClick(object sender, ItemClickEventArgs e) => ViewModel.OpenCommand.Execute(e.ClickedItem as CollectionCard);
}
