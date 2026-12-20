using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Veyra.Core.Playback;
using Veyra.Presentation.Services;
using Veyra.Presentation.ViewModels;

namespace Veyra.App.Views;

#pragma warning disable CA1822 // XAML event handlers must be instance methods.

/// <summary>Shared card templates (code-behind needed for x:Bind in a resource dictionary) and their card actions.</summary>
public sealed partial class CardTemplates : ResourceDictionary
{
    public CardTemplates() => InitializeComponent();

    private static CardActions Actions => new(App.Session, App.MainWindow);

    private void OnRowCardClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is MediaCard card)
        {
            App.MainWindow.Navigate(new DetailRoute(card.ContentId, (sender as FrameworkElement)?.Tag as string));
        }
    }

    /// <summary>Continue Watching cards resume straight away.</summary>
    private void OnRowLandscapeClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is MediaCard card)
        {
            App.MainWindow.Navigate(new PlayerRoute(new PlayRequest(card.Item.PlayContentId ?? card.ContentId)
            {
                BandwidthCapKbps = App.Session.Preferences.MaxBitrateKbps,
            }));
        }
    }

    private void OnCardPointerEntered(object sender, PointerRoutedEventArgs e) => SetHover(sender, true);

    private void OnCardPointerExited(object sender, PointerRoutedEventArgs e) => SetHover(sender, false);

    private static void SetHover(object sender, bool on)
    {
        if ((sender as FrameworkElement)?.FindName("HoverLayer") is UIElement layer)
        {
            layer.Opacity = on ? 1 : 0;
        }
    }

    private void OnCardPlay(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is MediaCard card)
        {
            Actions.Play(card);
        }
    }

    private void OnCardMenu(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: MediaCard card } anchor)
        {
            BuildMenu(card, anchor).ShowAt(anchor);
        }
    }

    private void OnCardContextRequested(UIElement sender, ContextRequestedEventArgs args)
    {
        if ((sender as FrameworkElement)?.DataContext is not MediaCard card)
        {
            return;
        }

        MenuFlyout menu = BuildMenu(card, (FrameworkElement)sender);
        if (args.TryGetPosition(sender, out Windows.Foundation.Point point))
        {
            menu.ShowAt(sender, point);
        }
        else
        {
            menu.ShowAt((FrameworkElement)sender);
        }

        args.Handled = true;
    }

    /// <summary>The ⋮ menu, matching Silo's cards.</summary>
    private static MenuFlyout BuildMenu(MediaCard card, FrameworkElement anchor)
    {
        CardActions actions = Actions;
        var menu = new MenuFlyout();
        menu.Items.Add(Item("Play", "\uF5B0", () => actions.Play(card)));
        menu.Items.Add(Item("Details", "\uE946", () => actions.Open(card)));
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(Item(card.IsPlayed ? "Mark Unwatched" : "Mark Watched", card.IsPlayed ? "\uE7BA" : "\uE73E",
            () => Run(anchor, () => actions.SetWatchedAsync(card))));
        bool inWatchlist = card.Item.UserState?.InWatchlist == true;
        menu.Items.Add(Item(inWatchlist ? "Remove from Watchlist" : "Add to Watchlist", "\uE8FD",
            () => Run(anchor, () => actions.SetWatchlistAsync(card, !inWatchlist))));
        bool favourite = card.Item.UserState?.IsFavorite == true;
        menu.Items.Add(Item(favourite ? "Remove from Favorites" : "Add to Favorites", "\uEB51",
            () => Run(anchor, () => actions.SetFavoriteAsync(card, !favourite))));
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(Item("View Play History", "\uE81C", () => actions.ViewHistory(card)));
        if (actions.CanRefreshMetadata)
        {
            menu.Items.Add(Item("Refresh Metadata", "\uE72C", () => Run(anchor, () => actions.RefreshMetadataAsync(card), "Metadata refresh queued.")));
        }

        if (card.IsResumable)
        {
            menu.Items.Add(new MenuFlyoutSeparator());
            menu.Items.Add(Item(card.Item.ItemSource == "next_up" ? "Remove from Next Up" : "Remove from Continue Watching", "\uE711",
                () => Run(anchor, () => actions.RemoveFromContinueWatchingAsync(card))));
        }

        return menu;
    }

    private static MenuFlyoutItem Item(string text, string glyph, Action action)
    {
        var item = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph } };
        item.Click += (_, _) => action();
        return item;
    }

    private static async void Run(FrameworkElement anchor, Func<Task<string?>> action, string? success = null)
    {
        string? error = await action();
        if (error is null)
        {
            App.MainWindow.RefreshCurrentPage();
            if (success is null)
            {
                return;
            }
        }

        if (anchor.XamlRoot is { } root)
        {
            await new ContentDialog
            {
                XamlRoot = root,
                Title = error is null ? "Done" : "That didn't work",
                Content = error ?? success,
                CloseButtonText = "OK",
            }.ShowAsync();
        }
    }
}
