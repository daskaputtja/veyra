using Microsoft.UI.Xaml;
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
        ViewModel.Loaded += (_, day) => DispatcherQueue.TryEnqueue(() => ScrollTo(day));
    }

    public CalendarViewModel ViewModel { get; }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        await ViewModel.LoadAsync();
    }

    private void OnEntryClick(object sender, ItemClickEventArgs e) => ViewModel.OpenCommand.Execute(e.ClickedItem as CalendarEntry);

    private void OnFilterClick(object sender, RoutedEventArgs e) =>
        ViewModel.SelectFilterCommand.Execute((sender as FrameworkElement)?.Tag as CalendarFilterOption);

    private void OnDayClick(object sender, RoutedEventArgs e) =>
        ScrollTo(ViewModel.SelectDay((sender as FrameworkElement)?.Tag as CalendarDayChip), fromTop: true);

    /// <summary>Seven equal columns across the page, like Silo's week strip.</summary>
    private void OnWeekPanelSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (sender is ItemsWrapGrid panel && e.NewSize.Width > 0)
        {
            panel.ItemWidth = Math.Floor(e.NewSize.Width / 7);
        }
    }

    /// <summary>Brings a day's section to the top; with no section (nothing airs that day) stays put.</summary>
    private void ScrollTo(CalendarDayGroup? day, bool fromTop = false)
    {
        if (day is null)
        {
            if (fromTop)
            {
                return;
            }

            Scroller.ChangeView(null, 0, null, disableAnimation: true);
            return;
        }

        if (DayList.ContainerFromItem(day) is not UIElement section)
        {
            return;
        }

        double y = section.TransformToVisual((UIElement)Scroller.Content).TransformPoint(default).Y;
        Scroller.ChangeView(null, Math.Max(0, y - 8), null, disableAnimation: !fromTop);
    }
}
