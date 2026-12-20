using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Navigation;
using Veyra.Presentation.ViewModels;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;

namespace Veyra.App.Views;

public sealed partial class WatchPartyPage : Page
{
    public WatchPartyPage()
    {
        ViewModel = new WatchPartyViewModel(App.Party, App.Session, App.MainWindow);
        InitializeComponent();
        Unloaded += (_, _) => ViewModel.Dispose();
    }

    public WatchPartyViewModel ViewModel { get; }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        if (e.Parameter is string code)
        {
            ViewModel.JoinText = code;
        }

        await ViewModel.LoadAsync();
    }

    private void OnJoinKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            ViewModel.JoinCommand.Execute(null);
        }
    }

    private void OnCopyInvite(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        if (ViewModel.InviteLink is { } link)
        {
            var package = new DataPackage();
            package.SetText($"Join my Watch Party on Silo: {link}  (code {ViewModel.Code})");
            Clipboard.SetContent(package);
            ViewModel.Notice = "Invite copied. Paste it to whoever you're watching with.";
        }
    }
}
