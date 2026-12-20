using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Veyra.Presentation.ViewModels;

namespace Veyra.App.Views;

public sealed partial class ForYouPage : Page, IRefreshable
{
    public ForYouPage()
    {
        ViewModel = new ForYouViewModel(App.Session, App.MainWindow);
        InitializeComponent();
    }

    public ForYouViewModel ViewModel { get; }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        await ViewModel.LoadAsync();
    }

    public void Refresh() => ViewModel.LoadCommand.Execute(null);
}
