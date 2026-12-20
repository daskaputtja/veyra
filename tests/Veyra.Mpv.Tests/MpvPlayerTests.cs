using System.Diagnostics;
using Veyra.Mpv;
using Xunit;

namespace Veyra.Mpv.Tests;

/// <summary>
/// Integration tests against a real libmpv, headless (vo=null, ao=null).
/// They need libmpv and ffmpeg on the machine; they skip themselves otherwise.
/// </summary>
public sealed class MpvPlayerTests : IClassFixture<MediaFixture>
{
    private readonly MediaFixture _media;

    public MpvPlayerTests(MediaFixture media) => _media = media;

    private static MpvPlayer CreateHeadless() => MpvPlayer.Create(new MpvPlayerOptions
    {
        VideoOutput = "null",
        AudioOutput = "null",
        HardwareDecoding = "no",
        LogLevel = "warn",
    });

    /// <summary>With VEYRA_REQUIRE_MPV=1 (set in CI), missing libmpv or ffmpeg is a failure, not a silent pass.</summary>
    [Fact]
    public void EnvironmentIsReadyWhenRequired()
    {
        if (Environment.GetEnvironmentVariable("VEYRA_REQUIRE_MPV") != "1") return;
        Assert.True(MediaFixture.MpvAvailable, "libmpv could not be loaded");
        Assert.True(_media.Ready, "ffmpeg could not generate the sample file");
    }

    [Fact]
    public void ReportsApiVersion2()
    {
        if (!MediaFixture.MpvAvailable) return;
        Assert.Equal(2, MpvPlayer.ClientApiVersion.Major);
    }

    [Fact]
    public async Task LoadsFileExposesTracksChaptersAndDuration()
    {
        if (!_media.Ready) return;
        using var player = CreateHeadless();
        var loaded = new TaskCompletionSource();
        player.FileLoaded += (_, _) => loaded.TrySetResult();

        player.Load(new Uri(_media.FilePath));
        await loaded.Task.WaitAsync(TimeSpan.FromSeconds(10));

        var tracks = player.GetTracks();
        Assert.Single(tracks, t => t.Type == "video");
        var audio = tracks.Where(t => t.Type == "audio").ToList();
        Assert.Equal(2, audio.Count);
        Assert.Contains(audio, a => a.Language == "eng");
        Assert.Contains(audio, a => a.Language == "fra");
        var sub = Assert.Single(tracks, t => t.Type == "sub");
        Assert.Equal("subrip", sub.Codec);

        Assert.Equal(2, player.GetChapters().Count);
        Assert.InRange(player.GetDouble("duration") ?? 0, 5.5, 6.5);
    }

    [Fact]
    public async Task ResumesAtStartPositionAndSeeks()
    {
        if (!_media.Ready) return;
        using var player = CreateHeadless();
        var restarted = new TaskCompletionSource();
        player.PlaybackRestarted += (_, _) => restarted.TrySetResult();

        player.Load(new Uri(_media.FilePath), startSeconds: 3);
        await restarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.InRange(player.GetDouble("time-pos") ?? -1, 2.9, 3.6);

        var seeked = new TaskCompletionSource();
        player.PlaybackRestarted += (_, _) => seeked.TrySetResult();
        player.Command("seek", "1", "absolute+exact");
        await seeked.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.InRange(player.GetDouble("time-pos") ?? -1, 0.9, 1.6);
    }

    [Fact]
    public async Task SwitchesAudioAndSubtitleTracks()
    {
        if (!_media.Ready) return;
        using var player = CreateHeadless();
        var loaded = new TaskCompletionSource();
        player.FileLoaded += (_, _) => loaded.TrySetResult();
        player.Load(new Uri(_media.FilePath));
        await loaded.Task.WaitAsync(TimeSpan.FromSeconds(10));

        player.SetProperty("aid", "2");
        player.SetProperty("sid", "1");
        Assert.Equal("2", player.GetString("aid"));
        Assert.Equal("1", player.GetString("sid"));
        player.SetProperty("sid", "no");
        Assert.Equal("no", player.GetString("sid"));
    }

    [Fact]
    public async Task RaisesEndFileAtEndOfStream()
    {
        if (!_media.Ready) return;
        using var player = CreateHeadless();
        var eof = new TaskCompletionSource<bool>();
        player.PropertyChanged += (_, e) =>
        {
            if (e.Name == MpvProperties.EofReached && e.Value is true) eof.TrySetResult(true);
        };
        player.SetProperty("speed", 4.0);
        player.Load(new Uri(_media.FilePath), startSeconds: 4);
        Assert.True(await eof.Task.WaitAsync(TimeSpan.FromSeconds(15)));
    }

    [Fact]
    public async Task ReportsLoadErrors()
    {
        if (!MediaFixture.MpvAvailable) return;
        using var player = CreateHeadless();
        var ended = new TaskCompletionSource<MpvEndFileEventArgs>();
        player.EndFile += (_, e) => ended.TrySetResult(e);
        player.Load(new Uri(Path.Combine(Path.GetTempPath(), "does-not-exist-veyra.mkv")));
        var result = await ended.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(MpvEndFileReason.Error, result.Reason);
        Assert.NotNull(result.ErrorText);
    }

    [Fact]
    public void FormatsAndEscapesHeaders()
    {
        var headers = new Dictionary<string, string>
        {
            ["Authorization"] = "Bearer abc",
            ["X-Test"] = "a,b",
        };
        Assert.Equal("Authorization: Bearer abc,X-Test: a\\,b", MpvPlayer.FormatHeaders(headers));
        Assert.Throws<ArgumentException>(() => MpvPlayer.FormatHeaders(new Dictionary<string, string> { ["Bad:Name"] = "x" }));
    }
}

public sealed class MediaFixture : IDisposable
{
    public static bool MpvAvailable
    {
        get
        {
            try { _ = MpvPlayer.ClientApiVersion; return true; }
            catch (DllNotFoundException) { return false; }
        }
    }

    public string Directory { get; } = Path.Combine(Path.GetTempPath(), "veyra-mpv-" + Guid.NewGuid().ToString("N"));
    public string FilePath => Path.Combine(Directory, "sample.mkv");
    public bool Ready { get; }

    public MediaFixture()
    {
        if (!MpvAvailable) return;
        System.IO.Directory.CreateDirectory(Directory);
        File.WriteAllText(Path.Combine(Directory, "sub.srt"), "1\n00:00:00,500 --> 00:00:02,000\nHello\n");
        File.WriteAllText(Path.Combine(Directory, "chapters.txt"),
            ";FFMETADATA1\n[CHAPTER]\nTIMEBASE=1/1000\nSTART=0\nEND=3000\ntitle=Intro\n[CHAPTER]\nTIMEBASE=1/1000\nSTART=3000\nEND=6000\ntitle=Main\n");
        var psi = new ProcessStartInfo("ffmpeg")
        {
            WorkingDirectory = Directory,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
        };
        foreach (var a in ("-y -loglevel error -f lavfi -i testsrc2=size=320x180:rate=24:duration=6 " +
                 "-f lavfi -i sine=frequency=440:duration=6 -f lavfi -i sine=frequency=660:duration=6 " +
                 "-i sub.srt -i chapters.txt -map 0:v -map 1:a -map 2:a -map 3:s -map_metadata 4 -map_chapters 4 " +
                 "-c:v libx264 -preset ultrafast -c:a aac -c:s srt " +
                 "-metadata:s:a:0 language=eng -metadata:s:a:1 language=fra -metadata:s:s:0 language=eng sample.mkv")
                 .Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            psi.ArgumentList.Add(a);
        }
        try
        {
            using var p = Process.Start(psi)!;
            p.WaitForExit(60_000);
            Ready = p.ExitCode == 0 && File.Exists(FilePath);
        }
        catch (System.ComponentModel.Win32Exception)
        {
            Ready = false;
        }
    }

    public void Dispose()
    {
        try { System.IO.Directory.Delete(Directory, true); } catch (IOException) { }
    }
}
