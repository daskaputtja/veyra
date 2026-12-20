using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Veyra.Presentation.Services;
using Veyra.Presentation.ViewModels;

namespace Veyra.App.Views;

public sealed partial class CollectionPage : Page
{
    public CollectionPage()
    {
        ViewModel = new CollectionViewModel(App.Session, App.MainWindow);
        InitializeComponent();
        ItemsGrid.Loaded += (_, _) =>
        {
            if (FindScrollViewer(ItemsGrid) is { } scroller)
            {
                scroller.ViewChanged += (_, _) =>
                {
                    if (scroller.VerticalOffset > scroller.ScrollableHeight - (scroller.ViewportHeight * 2))
                    {
                        ViewModel.LoadMoreCommand.Execute(null);
                    }
                };
            }
        };
    }

    public CollectionViewModel ViewModel { get; }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        if (e.Parameter is CollectionRoute route)
        {
            await ViewModel.LoadAsync(route);
        }
    }

    private void OnItemClick(object sender, ItemClickEventArgs e) => ViewModel.OpenCommand.Execute(e.ClickedItem as MediaCard);

    private static ScrollViewer? FindScrollViewer(DependencyObject root)
    {
        if (root is ScrollViewer sv)
        {
            return sv;
        }

        for (int i = 0; i < Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(root); i++)
        {
            if (FindScrollViewer(Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(root, i)) is { } found)
            {
                return found;
            }
        }

        return null;
    }
}
