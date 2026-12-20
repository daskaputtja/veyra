using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Veyra.Presentation.ViewModels;

namespace Veyra.App.Views;

public sealed partial class CalendarPage : Page
{
    public CalendarPage()
    {
        ViewModel = new CalendarViewModel(App.Session, App.MainWindow);
        InitializeComponent();
    }

    public CalendarViewModel ViewModel { get; }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        await ViewModel.LoadAsync();
    }

    private void OnEntryClick(object sender, ItemClickEventArgs e) => ViewModel.OpenCommand.Execute(e.ClickedItem as CalendarEntry);
}
