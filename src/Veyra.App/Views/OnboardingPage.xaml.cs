using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Navigation;
using Veyra.Presentation.Services;
using Veyra.Presentation.ViewModels;
using Windows.System;

namespace Veyra.App.Views;

public sealed partial class OnboardingPage : Page
{
    public OnboardingPage()
    {
        ViewModel = new OnboardingViewModel(App.Session, App.MainWindow.UiThread);
        ViewModel.Completed += (_, _) => App.MainWindow.ShowShell();
        InitializeComponent();
    }

    public OnboardingViewModel ViewModel { get; }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        if (App.Session.Account is not null && App.Session.Profile is null)
        {
            // "Switch profile": keep the session, show the picker.
            await ViewModel.ShowProfilesAsync();
            return;
        }

        await ViewModel.StartAsync();
        if (ViewModel.IsServerStep)
        {
            AddressBox.Focus(FocusState.Programmatic);
        }
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        ViewModel.Dispose();
    }

    private void OnAddressKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            ViewModel.ConnectCommand.Execute(null);
        }
    }

    private void OnPasswordChanged(object sender, RoutedEventArgs e) => ViewModel.Password = PasswordInput.Password;

    private void OnPasswordKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            ViewModel.SignInCommand.Execute(null);
            PasswordInput.Password = string.Empty;
        }
    }

    private void OnPinChanged(object sender, RoutedEventArgs e) => ViewModel.Pin = PinInput.Password;

    private void OnPinKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            ViewModel.SubmitPinCommand.Execute(null);
            PinInput.Password = string.Empty;
        }
    }

    private void OnRecentServerClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: SavedServer server })
        {
            ViewModel.ConnectRecentCommand.Execute(server);
        }
    }

    private void OnProfileClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: ProfileChoice choice })
        {
            ViewModel.ChooseProfileCommand.Execute(choice);
            if (choice.IsLocked)
            {
                PinInput.Password = string.Empty;
                PinInput.Focus(FocusState.Programmatic);
            }
        }
    }
}
