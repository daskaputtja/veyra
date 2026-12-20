using System.Diagnostics;
using System.Net;
using Veyra.Presentation.Images;
using Xunit;

namespace Veyra.Core.Tests;

public sealed class ArtworkLoaderTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "veyra-art-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, true);
        }
    }

    [Theory]
    [InlineData("webp")]
    [InlineData("jpg")]
    [InlineData("png")]
    public void DecodesAndDownscalesEveryFormat(string format)
    {
        byte[]? bytes = MakeImage(format, 1000, 1500);
        if (bytes is null) return; // ffmpeg not available
        DecodedImage image = ArtworkLoader.Decode(bytes, 320)!;
        Assert.Equal(320, image.Width);
        Assert.Equal(480, image.Height);
        Assert.Equal(320 * 480 * 4, image.Pixels.Length);
        Assert.Contains(image.Pixels, b => b != 0);
    }

    [Fact]
    public void KeepsSmallImagesAtTheirSize()
    {
        byte[]? bytes = MakeImage("webp", 200, 300);
        if (bytes is null) return;
        DecodedImage image = ArtworkLoader.Decode(bytes, 320)!;
        Assert.Equal((200, 300), (image.Width, image.Height));
    }

    [Fact]
    public void RejectsNonImages() => Assert.Null(ArtworkLoader.Decode("<html>login</html>"u8.ToArray(), 320));

    [Fact]
    public async Task SharesDownloadsCachesOnDiskAndReportsFailures()
    {
        byte[]? webp = MakeImage("webp", 600, 900);
        if (webp is null) return;
        int hits = 0;
        var handler = new Stub(req =>
        {
            Interlocked.Increment(ref hits);
            return req.RequestUri!.AbsolutePath.EndsWith("missing.webp", StringComparison.Ordinal)
                ? new HttpResponseMessage(HttpStatusCode.NotFound)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(webp) };
        });
        using var loader = new ArtworkLoader(_dir, handler);
        var failures = new List<string>();
        loader.Failed += (_, f) => failures.Add(f);

        var a = new Uri("https://silo.test/api/v2/artwork/k/w500.r1.webp?exp=1&sig=a");
        var b = new Uri("https://silo.test/api/v2/artwork/k/w500.r1.webp?exp=2&sig=b"); // same image, re-signed
        DecodedImage?[] results = await Task.WhenAll(loader.LoadAsync(a, 300), loader.LoadAsync(a, 300));
        Assert.All(results, r => Assert.Equal(300, r!.Width));
        Assert.Equal(1, hits);
        Assert.NotNull(await loader.LoadAsync(b, 300));
        Assert.Equal(1, hits);

        using var fresh = new ArtworkLoader(_dir, handler);
        Assert.NotNull(await fresh.LoadAsync(b, 150));
        Assert.Equal(1, hits); // served from the disk cache

        Assert.Null(await loader.LoadAsync(new Uri("https://silo.test/api/v2/artwork/missing.webp?sig=x"), 300));
        Assert.Contains(failures, f => f.Contains("HTTP 404", StringComparison.Ordinal) && !f.Contains("sig=", StringComparison.Ordinal));
    }

    private byte[]? MakeImage(string format, int w, int h)
    {
        Directory.CreateDirectory(_dir);
        string path = Path.Combine(_dir, $"src-{w}x{h}.{format}");
        try
        {
            var psi = new ProcessStartInfo("ffmpeg") { RedirectStandardError = true };
            foreach (string arg in new[] { "-y", "-loglevel", "error", "-f", "lavfi", "-i", $"testsrc2=size={w}x{h}", "-frames:v", "1", path })
            {
                psi.ArgumentList.Add(arg);
            }

            using Process p = Process.Start(psi)!;
            p.WaitForExit(30_000);
            return p.ExitCode == 0 ? File.ReadAllBytes(path) : null;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    private sealed class Stub(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }
}
