using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace Veyra.App;

/// <summary>Small pure functions used from x:Bind expressions.</summary>
public static class Ui
{
    public static Visibility Visible(bool value) => value ? Visibility.Visible : Visibility.Collapsed;

    public static Visibility Hidden(bool value) => value ? Visibility.Collapsed : Visibility.Visible;

    public static Visibility VisibleIf(object? value) => value is null || (value is string s && s.Length == 0) ? Visibility.Collapsed : Visibility.Visible;

    public static Visibility HiddenIf(object? value) => value is null ? Visibility.Visible : Visibility.Collapsed;

    public static bool Not(bool value) => !value;


    public static bool IsSet(string? value) => !string.IsNullOrEmpty(value);

    public static Visibility IsSetVisible(string? value) => string.IsNullOrEmpty(value) ? Visibility.Collapsed : Visibility.Visible;

    /// <summary>A decoded-to-size bitmap for an artwork URI (null shows nothing).</summary>
    public static ImageSource? Image(Uri? uri) => uri is null ? null : new BitmapImage(uri);

    public static ImageSource? ImageSized(Uri? uri, int decodeWidth) =>
        uri is null ? null : new BitmapImage(uri) { DecodePixelWidth = decodeWidth, DecodePixelType = DecodePixelType.Logical };

    /// <summary>Width in pixels of a progress bar filled to <paramref name="fraction"/> of <paramref name="total"/>.</summary>
    public static double Fill(double fraction, double total) => Math.Clamp(fraction, 0, 1) * total;

    public static GridLength Star(double fraction) => new(Math.Max(0.0001, fraction), GridUnitType.Star);

    public static GridLength StarRemainder(double fraction) => new(Math.Max(0.0001, 1 - fraction), GridUnitType.Star);

    public static string Glyph(bool condition, string whenTrue, string whenFalse) => condition ? whenTrue : whenFalse;

    public static double Opacity(bool dim) => dim ? 0.45 : 1;

    /// <summary>1 when <paramref name="shown"/>, else 0 (keeps the element's space, unlike Visibility).</summary>
    public static double Shown(bool shown) => shown ? 1 : 0;

    /// <summary>A solid brush picked by a condition, from "#AARRGGBB" colours.</summary>
    public static SolidColorBrush Brush(bool condition, string whenTrue, string whenFalse) => new(ParseColor(condition ? whenTrue : whenFalse));

    private static Windows.UI.Color ParseColor(string hex)
    {
        uint argb = uint.Parse(hex.TrimStart('#'), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture);
        if (hex.TrimStart('#').Length == 6)
        {
            argb |= 0xFF000000;
        }

        return Windows.UI.Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb);
    }

    public static string Number(int n) => n.ToString(System.Globalization.CultureInfo.InvariantCulture);

    public static string Count(int? n) => n?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
}
