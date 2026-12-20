using Microsoft.UI.Xaml;

namespace Veyra.App.Views;

/// <summary>Shared card templates (code-behind needed for x:Bind in a resource dictionary).</summary>
public sealed partial class CardTemplates : ResourceDictionary
{
    public CardTemplates() => InitializeComponent();
}
