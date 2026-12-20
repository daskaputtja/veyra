using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Veyra.Presentation.ViewModels;

namespace Veyra.App.Views;

public sealed partial class SearchPage : Page
{
    public SearchPage()
    {
        ViewModel = new SearchViewModel(App.Session, App.MainWindow);
        InitializeComponent();
        ViewModel.People.CollectionChanged += (_, _) => Bindings.Update();
    }

    public SearchViewModel ViewModel { get; }

    public bool HasPeople => ViewModel.People.Count > 0;

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        SetQuery(e.Parameter as string);
        QueryBox.Focus(FocusState.Programmatic);
    }

    public void SetQuery(string? query)
    {
        if (!string.IsNullOrEmpty(query))
        {
            ViewModel.Query = query;
            QueryBox.SelectionStart = query.Length;
        }
    }

    private void OnItemClick(object sender, ItemClickEventArgs e) => ViewModel.OpenCommand.Execute(e.ClickedItem as MediaCard);

    private void OnPersonClick(object sender, ItemClickEventArgs e) => ViewModel.OpenPersonCommand.Execute(e.ClickedItem as PersonCard);
}
