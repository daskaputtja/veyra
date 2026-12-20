using Microsoft.UI.Xaml.Controls;
using Veyra.Presentation.ViewModels;

namespace Veyra.App.Views;

public sealed partial class SettingsPage : Page
{
    public SettingsPage()
    {
        ViewModel = new SettingsViewModel(App.Session, App.MainWindow);
        InitializeComponent();
    }

    public SettingsViewModel ViewModel { get; }
}
