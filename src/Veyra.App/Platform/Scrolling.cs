using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Veyra.App.Platform;

/// <summary>Infinite scrolling for list and grid views.</summary>
public static class Scrolling
{
    /// <summary>Calls <paramref name="loadMore"/> when the view scrolls within two screens of its end.</summary>
    public static void LoadMoreNearEnd(ListViewBase view, Action loadMore)
    {
        ArgumentNullException.ThrowIfNull(view);
        void Hook()
        {
            if (Find(view) is { } scroller)
            {
                scroller.ViewChanged += (_, _) =>
                {
                    if (scroller.VerticalOffset > scroller.ScrollableHeight - (scroller.ViewportHeight * 2))
                    {
                        loadMore();
                    }
                };
            }
        }

        if (view.IsLoaded)
        {
            Hook();
        }
        else
        {
            view.Loaded += (_, _) => Hook();
        }
    }

    /// <summary>The first ScrollViewer in <paramref name="root"/>'s visual tree, the root included.</summary>
    internal static ScrollViewer? FindScroller(DependencyObject root) => Find(root);

    private static ScrollViewer? Find(DependencyObject root)
    {
        if (root is ScrollViewer sv)
        {
            return sv;
        }

        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            if (Find(VisualTreeHelper.GetChild(root, i)) is { } found)
            {
                return found;
            }
        }

        return null;
    }
}
