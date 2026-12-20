using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using SkiaSharp;

namespace Veyra.Presentation.Images;

/// <summary>A decoded image: 32-bit BGRA, premultiplied alpha, ready for a WriteableBitmap.</summary>
public sealed record DecodedImage(int Width, int Height, byte[] Pixels)
{
    public long Bytes => Pixels.LongLength;
}

/// <summary>
/// Fetches and decodes artwork. Silo serves its cached art as WebP, which Windows can only show
/// with an optional codec, so every format (WebP, JPEG, PNG, GIF) is decoded here with Skia,
/// downscaled to the size it is shown at. Bytes are cached on disk and decoded images in memory.
/// </summary>
public sealed class ArtworkLoader : IDisposable
{
    private const long MemoryBudgetBytes = 160L * 1024 * 1024;
    private static readonly TimeSpan DiskLifetime = TimeSpan.FromDays(14);

    private readonly HttpClient _http;
    private readonly string _cacheDir;
    private readonly SemaphoreSlim _downloads = new(6, 6);
    private readonly ConcurrentDictionary<string, Task<DecodedImage?>> _inflight = new();
    private readonly LinkedList<(string Key, DecodedImage Image)> _lru = new();
    private readonly Dictionary<string, LinkedListNode<(string Key, DecodedImage Image)>> _index = [];
    private readonly object _lruLock = new();
    private long _memoryBytes;

    public ArtworkLoader(string cacheDir, HttpMessageHandler? handler = null)
    {
        _cacheDir = Directory.CreateDirectory(cacheDir).FullName;
        _http = new HttpClient(handler ?? new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            MaxConnectionsPerServer = 8,
        }, handler is null)
        {
            Timeout = TimeSpan.FromSeconds(30),
        };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("Veyra");
        _http.DefaultRequestHeaders.Accept.ParseAdd("image/webp,image/png,image/jpeg,image/*;q=0.8");
    }

    /// <summary>Raised when an image can't be loaded, with the URL (query removed) and the reason.</summary>
    public event EventHandler<string>? Failed;

    /// <summary>Loads <paramref name="uri"/> decoded to at most <paramref name="maxWidth"/> pixels wide; null on failure.</summary>
    public Task<DecodedImage?> LoadAsync(Uri uri, int maxWidth, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(uri);
        string key = CacheKey(uri) + "@" + maxWidth.ToString(System.Globalization.CultureInfo.InvariantCulture);
        lock (_lruLock)
        {
            if (_index.TryGetValue(key, out var node))
            {
                _lru.Remove(node);
                _lru.AddFirst(node);
                return Task.FromResult<DecodedImage?>(node.Value.Image);
            }
        }

        // Callers cancel when a card scrolls away; the shared load keeps going for the next viewer.
        Task<DecodedImage?> shared = _inflight.GetOrAdd(key, _ => LoadCoreAsync(uri, key, maxWidth));
        return cancellationToken.CanBeCanceled ? shared.WaitAsync(cancellationToken) : shared;
    }

    private async Task<DecodedImage?> LoadCoreAsync(Uri uri, string key, int maxWidth)
    {
        try
        {
            byte[]? bytes = await GetBytesAsync(uri).ConfigureAwait(false);
            if (bytes is null)
            {
                return null;
            }

            DecodedImage? image = await Task.Run(() => Decode(bytes, maxWidth)).ConfigureAwait(false);
            if (image is null)
            {
                Failed?.Invoke(this, $"{Describe(uri)}: could not decode ({Sniff(bytes)}, {bytes.Length} bytes)");
                return null;
            }

            Remember(key, image);
            return image;
        }
        finally
        {
            _inflight.TryRemove(key, out _);
        }
    }

    /// <summary>Decodes and downscales any image format Skia knows. Public for tests.</summary>
    public static DecodedImage? Decode(byte[] bytes, int maxWidth)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        using var data = SKData.CreateCopy(bytes);
        using SKCodec? codec = SKCodec.Create(data);
        if (codec is null)
        {
            return null;
        }

        SKImageInfo source = codec.Info;
        if (source.Width <= 0 || source.Height <= 0)
        {
            return null;
        }

        // Let the codec do cheap power-of-two downscaling (JPEG/WebP), then resample precisely.
        float scale = maxWidth > 0 && source.Width > maxWidth ? (float)maxWidth / source.Width : 1f;
        SKSizeI decodedSize = scale < 1f ? codec.GetScaledDimensions(scale) : new SKSizeI(source.Width, source.Height);
        var decodeInfo = new SKImageInfo(decodedSize.Width, decodedSize.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var decoded = new SKBitmap(decodeInfo);
        SKCodecResult result = codec.GetPixels(decodeInfo, decoded.GetPixels());
        if (result is not (SKCodecResult.Success or SKCodecResult.IncompleteInput))
        {
            return null;
        }

        int targetWidth = scale < 1f ? Math.Max(1, maxWidth) : decodedSize.Width;
        int targetHeight = Math.Max(1, (int)Math.Round((double)source.Height * targetWidth / source.Width));
        if (targetWidth == decoded.Width && targetHeight == decoded.Height)
        {
            return new DecodedImage(decoded.Width, decoded.Height, decoded.Bytes);
        }

        using SKBitmap resized = decoded.Resize(new SKImageInfo(targetWidth, targetHeight, SKColorType.Bgra8888, SKAlphaType.Premul),
            new SKSamplingOptions(SKCubicResampler.Mitchell));
        return resized is null ? null : new DecodedImage(resized.Width, resized.Height, resized.Bytes);
    }

    public void Dispose()
    {
        _http.Dispose();
        _downloads.Dispose();
    }

    private async Task<byte[]?> GetBytesAsync(Uri uri)
    {
        string file = Path.Combine(_cacheDir, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(CacheKey(uri)))) + ".img");
        try
        {
            var info = new FileInfo(file);
            if (info.Exists && info.Length > 0 && DateTime.UtcNow - info.LastWriteTimeUtc < DiskLifetime)
            {
                return await File.ReadAllBytesAsync(file).ConfigureAwait(false);
            }
        }
        catch (IOException)
        {
        }

        await _downloads.WaitAsync().ConfigureAwait(false);
        try
        {
            using HttpResponseMessage response = await _http.GetAsync(uri).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                Failed?.Invoke(this, $"{Describe(uri)}: HTTP {(int)response.StatusCode}");
                return null;
            }

            byte[] bytes = await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
            try
            {
                string temp = file + "." + Environment.CurrentManagedThreadId + ".tmp";
                await File.WriteAllBytesAsync(temp, bytes).ConfigureAwait(false);
                File.Move(temp, file, overwrite: true);
            }
            catch (IOException)
            {
                // Cache write is best effort.
            }

            return bytes;
        }
        catch (HttpRequestException ex)
        {
            Failed?.Invoke(this, $"{Describe(uri)}: {ex.Message}");
            return null;
        }
        catch (TaskCanceledException)
        {
            Failed?.Invoke(this, $"{Describe(uri)}: timed out");
            return null;
        }
        finally
        {
            _downloads.Release();
        }
    }

    private void Remember(string key, DecodedImage image)
    {
        lock (_lruLock)
        {
            if (_index.ContainsKey(key))
            {
                return;
            }

            _index[key] = _lru.AddFirst((key, image));
            _memoryBytes += image.Bytes;
            while (_memoryBytes > MemoryBudgetBytes && _lru.Last is { } last)
            {
                _lru.RemoveLast();
                _index.Remove(last.Value.Key);
                _memoryBytes -= last.Value.Image.Bytes;
            }
        }
    }

    /// <summary>Signed links change their query but not their path; the path identifies the image.</summary>
    private static string CacheKey(Uri uri) => uri.GetLeftPart(UriPartial.Path);

    private static string Describe(Uri uri) => uri.GetLeftPart(UriPartial.Path);

    private static string Sniff(byte[] b) =>
        b.Length >= 12 && b[0] == 'R' && b[1] == 'I' && b[2] == 'F' && b[3] == 'F' && b[8] == 'W' && b[9] == 'E' && b[10] == 'B' && b[11] == 'P' ? "webp"
        : b.Length >= 3 && b[0] == 0xFF && b[1] == 0xD8 ? "jpeg"
        : b.Length >= 4 && b[0] == 0x89 && b[1] == 'P' ? "png"
        : b.Length >= 12 && b[4] == 'f' && b[5] == 't' && b[6] == 'y' && b[7] == 'p' ? "isobmff/avif"
        : b.Length > 0 && b[0] == '<' ? "html/xml"
        : "unknown";
}
