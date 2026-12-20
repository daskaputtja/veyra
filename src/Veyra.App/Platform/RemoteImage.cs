using System.Runtime.CompilerServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Veyra.Presentation.Images;

namespace Veyra.App.Platform;

/// <summary>
/// Attached properties that load server artwork through <see cref="ArtworkLoader"/> (WebP included)
/// into an <see cref="Image"/> or <see cref="PersonPicture"/>:
/// <c>platform:RemoteImage.Uri="{x:Bind Poster}" platform:RemoteImage.Width="320"</c>.
/// </summary>
public static class RemoteImage
{
    private static readonly ConditionalWeakTable<DependencyObject, CancellationTokenSource> Pending = new();
    private static ArtworkLoader? _loader;

    public static readonly DependencyProperty UriProperty = DependencyProperty.RegisterAttached(
        "Uri", typeof(Uri), typeof(RemoteImage), new PropertyMetadata(null, OnChanged));

    public static readonly DependencyProperty WidthProperty = DependencyProperty.RegisterAttached(
        "Width", typeof(int), typeof(RemoteImage), new PropertyMetadata(0, OnChanged));

    public static Uri? GetUri(DependencyObject element) => (Uri?)element?.GetValue(UriProperty);

    public static void SetUri(DependencyObject element, Uri? value) => element?.SetValue(UriProperty, value);

    public static int GetWidth(DependencyObject element) => element is null ? 0 : (int)element.GetValue(WidthProperty);

    public static void SetWidth(DependencyObject element, int value) => element?.SetValue(WidthProperty, value);

    public static ArtworkLoader Loader => _loader ??= CreateLoader();

    private static ArtworkLoader CreateLoader()
    {
        var loader = new ArtworkLoader(Path.Combine(AppPaths.Cache, "Artwork"));
        loader.Failed += (_, message) => Diagnostics.Log("Artwork: " + message);
        return loader;
    }

    private static async void OnChanged(DependencyObject element, DependencyPropertyChangedEventArgs e)
    {
        if (Pending.TryGetValue(element, out CancellationTokenSource? previous))
        {
            previous.Cancel();
            Pending.Remove(element);
        }

        Uri? uri = GetUri(element);
        Apply(element, null);
        if (uri is null)
        {
            return;
        }

        int logicalWidth = GetWidth(element) > 0 ? GetWidth(element) : 400;
        double scale = (element as UIElement)?.XamlRoot?.RasterizationScale ?? 1.5;
        int pixelWidth = (int)Math.Ceiling(logicalWidth * Math.Clamp(scale, 1, 3));
        var cts = new CancellationTokenSource();
        Pending.AddOrUpdate(element, cts);
        try
        {
            DecodedImage? image = await Loader.LoadAsync(uri, pixelWidth, cts.Token);
            if (image is null || cts.IsCancellationRequested || GetUri(element) != uri)
            {
                return;
            }

            var bitmap = new WriteableBitmap(image.Width, image.Height);
            using (Stream stream = bitmap.PixelBuffer.AsStream())
            {
                await stream.WriteAsync(image.Pixels);
            }

            bitmap.Invalidate();
            Apply(element, bitmap);
        }
        catch (OperationCanceledException)
        {
        }
#pragma warning disable CA1031 // A broken image must never take the page down.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            Diagnostics.Log($"Artwork: {uri.GetLeftPart(UriPartial.Path)}: {ex.Message}");
        }
    }

    private static void Apply(DependencyObject element, WriteableBitmap? bitmap)
    {
        switch (element)
        {
            case Image image:
                image.Source = bitmap;
                break;
            case PersonPicture picture:
                picture.ProfilePicture = bitmap;
                break;
        }
    }
}
