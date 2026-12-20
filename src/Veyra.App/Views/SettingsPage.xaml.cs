using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Veyra.App.Platform;
using Veyra.Presentation.Services;
using Veyra.Presentation.ViewModels;

namespace Veyra.App.Views;

public sealed partial class SettingsPage : Page
{
    public SettingsPage()
    {
        ViewModel = new SettingsViewModel(App.Session, App.MainWindow);
        InitializeComponent();
        ViewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SettingsViewModel.PreviewStyle))
            {
                UpdatePreview();
            }
        };
        UpdatePreview();
        AutoUpdateSwitch.IsOn = App.Session.Preferences.AutoUpdate;
        App.Updates.Changed += OnUpdatesChanged;
        Unloaded += (_, _) => App.Updates.Changed -= OnUpdatesChanged;
        ShowUpdateState();
    }

    private void OnUpdatesChanged(object? sender, EventArgs e) => DispatcherQueue.TryEnqueue(ShowUpdateState);

    private void ShowUpdateState()
    {
        Updates updates = App.Updates;
        UpdateStatus.Text = updates.State switch
        {
            UpdateState.NotInstalled => "Updates work in the installed version of Veyra (VeyraSetup.exe), not a copied folder.",
            UpdateState.Checking => "Checking for updates…",
            UpdateState.Downloading => "Downloading the new version…",
            UpdateState.UpToDate => "You have the latest version.",
            UpdateState.ReadyToRestart => $"Veyra {updates.PendingVersion} is ready to install.",
            UpdateState.Failed => "Couldn't check for updates: " + updates.LastError,
            _ => "Veyra checks for updates in the background.",
        };
        CheckUpdatesButton.IsEnabled = updates.State is UpdateState.Idle or UpdateState.UpToDate or UpdateState.Failed;
        RestartButton.Visibility = updates.State == UpdateState.ReadyToRestart ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
    }

    private async void OnCheckUpdates(object sender, Microsoft.UI.Xaml.RoutedEventArgs e) => await App.Updates.CheckAsync();

    private void OnRestartToUpdate(object sender, Microsoft.UI.Xaml.RoutedEventArgs e) => App.Updates.RestartToUpdate();

    private void OnAutoUpdateToggled(object sender, Microsoft.UI.Xaml.RoutedEventArgs e) =>
        App.Session.SavePreferences(App.Session.Preferences with { AutoUpdate = AutoUpdateSwitch.IsOn });

    public SettingsViewModel ViewModel { get; }

    /// <summary>Approximates the mpv rendering of the chosen style on a sample frame.</summary>
    private void UpdatePreview()
    {
        SubtitleStyle style = ViewModel.PreviewStyle;
        PreviewText.FontFamily = new FontFamily(style.Font);
        PreviewText.FontSize = 22 * style.SizePercent / 100.0;
        PreviewText.FontWeight = style.Bold ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;
        PreviewText.Foreground = new SolidColorBrush(Parse(style.Color));
        PreviewBox.Background = style.Background == "box"
            ? new SolidColorBrush(Windows.UI.Color.FromArgb(0xB3, 0, 0, 0))
            : null;
        PreviewBox.Margin = new Microsoft.UI.Xaml.Thickness(0, 0, 0, 12 + (style.Raise * 1.2));
    }

    private static Windows.UI.Color Parse(string argb)
    {
        string hex = argb.TrimStart('#');
        uint v = uint.Parse(hex, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture);
        return hex.Length == 8
            ? Windows.UI.Color.FromArgb((byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v)
            : Windows.UI.Color.FromArgb(255, (byte)(v >> 16), (byte)(v >> 8), (byte)v);
    }
}
