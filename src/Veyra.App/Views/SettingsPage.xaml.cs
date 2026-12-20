using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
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
    }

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
