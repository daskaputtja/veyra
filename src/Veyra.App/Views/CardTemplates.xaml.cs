using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Veyra.Core.Playback;
using Veyra.Presentation.Services;
using Veyra.Presentation.ViewModels;

namespace Veyra.App.Views;

/// <summary>Shared card templates (code-behind needed for x:Bind in a resource dictionary).</summary>
public sealed partial class CardTemplates : ResourceDictionary
{
    public CardTemplates() => InitializeComponent();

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
}
