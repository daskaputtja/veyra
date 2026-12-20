using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Veyra.Presentation.ViewModels;

namespace Veyra.App.Views;

public sealed partial class LibraryPage : Page, IRefreshable
{
    private ScrollViewer? _scroller;

    public LibraryPage()
    {
        ViewModel = new LibraryViewModel(App.Session, App.MainWindow);
        InitializeComponent();
        ItemsGrid.Loaded += (_, _) =>
        {
            _scroller = FindScrollViewer(ItemsGrid);
            if (_scroller is not null)
            {
                _scroller.ViewChanged += OnViewChanged;
            }
        };
    }

    public LibraryViewModel ViewModel { get; }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        if (e.Parameter is string libraryId)
        {
            await ViewModel.LoadAsync(libraryId);
        }
    }

    public void Refresh() => _ = ViewModel.ReloadAsync();

    /// <summary>Loads the next page when the user scrolls within two screens of the end.</summary>
    private void OnViewChanged(object? sender, ScrollViewerViewChangedEventArgs e)
    {
        if (_scroller is { } s && s.VerticalOffset > s.ScrollableHeight - (s.ViewportHeight * 2))
        {
            ViewModel.LoadMoreCommand.Execute(null);
        }
    }

    private void OnItemClick(object sender, ItemClickEventArgs e) => ViewModel.OpenCommand.Execute(e.ClickedItem as MediaCard);

    private void OnCollectionClick(object sender, ItemClickEventArgs e) => ViewModel.OpenCollectionCommand.Execute(e.ClickedItem as CollectionCard);

    private void OnTabChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (sender.SelectedItem?.Tag is string tab)
        {
            ViewModel.Tab = tab;
        }
    }

    private void OnLetter(object sender, RoutedEventArgs e) => ViewModel.SelectLetterCommand.Execute((sender as FrameworkElement)?.Tag as string);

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
