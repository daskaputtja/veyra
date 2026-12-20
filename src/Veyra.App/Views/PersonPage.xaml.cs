using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Veyra.Presentation.ViewModels;

namespace Veyra.App.Views;

public sealed partial class PersonPage : Page
{
    public PersonPage()
    {
        ViewModel = new PersonViewModel(App.Session, App.MainWindow);
        InitializeComponent();
    }

    public PersonViewModel ViewModel { get; }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        if (e.Parameter is string id)
        {
            await ViewModel.LoadAsync(id);
        }
    }

    private void OnItemClick(object sender, ItemClickEventArgs e) => ViewModel.OpenCommand.Execute(e.ClickedItem as MediaCard);
}
