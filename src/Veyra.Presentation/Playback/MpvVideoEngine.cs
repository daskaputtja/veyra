using Veyra.Core.Playback;
using Veyra.Mpv;

namespace Veyra.Presentation.Playback;

/// <summary>
/// Adapts <see cref="MpvPlayer"/> to the playback controller. Track selections requested before
/// the file has loaded are held and applied once mpv knows the file's tracks.
/// </summary>
public sealed class MpvVideoEngine : IVideoEngine, IDisposable
{
    private readonly object _lock = new();
    private readonly List<Action> _pending = [];
    private bool _fileLoaded;
    private bool _endRaised;
    private double _position;
    private double _subtitleBaseDelay;
    private double _subtitleUserDelay;
    private bool _paused;

    public MpvVideoEngine(MpvPlayer player)
    {
        Player = player ?? throw new ArgumentNullException(nameof(player));
        Player.FileLoaded += OnFileLoaded;
        Player.PlaybackRestarted += OnRestarted;
        Player.EndFile += OnEndFile;
        Player.PropertyChanged += OnPropertyChanged;
    }

    public MpvPlayer Player { get; }

    public double Position => _position;

    public bool IsPaused => _paused;

    /// <summary>True while mpv waits for network data.</summary>
    public bool IsBuffering { get; private set; }

    public bool IsStalled => IsBuffering;

    public void SetRate(double rate)
    {
        try
        {
            Player.SetProperty("speed", Math.Clamp(rate, 0.25, 4));
        }
        catch (MpvException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
    }

    /// <summary>Live figures for the playback info panel; anything mpv can't report right now is left unknown.</summary>
    public EngineStats ReadStats()
    {
        try
        {
            MpvPlayer p = Player;
            return new EngineStats
            {
                Engine = p.GetString("mpv-version"),
                VideoCodec = p.GetString("video-format"),
                AudioCodec = p.GetString("audio-codec-name"),
                VideoWidth = Int(p.GetInt64("video-params/w")),
                VideoHeight = Int(p.GetInt64("video-params/h")),
                WindowWidth = Int(p.GetInt64("osd-width")),
                WindowHeight = Int(p.GetInt64("osd-height")),
                HardwareDecoder = p.GetString("hwdec-current"),
                SourceFps = p.GetDouble("container-fps"),
                DisplayFps = p.GetDouble("display-fps"),
                DroppedFrames = p.GetInt64("frame-drop-count"),
                DecoderDroppedFrames = p.GetInt64("decoder-frame-drop-count"),
                DelayedFrames = p.GetInt64("vo-delayed-frame-count"),
                OutputPrimaries = p.GetString("video-target-params/primaries"),
                OutputTransfer = p.GetString("video-target-params/gamma"),
                PixelFormat = p.GetString("video-params/hw-pixelformat") ?? p.GetString("video-params/pixelformat"),
                AudioSampleRate = Int(p.GetInt64("audio-params/samplerate")),
                AudioChannels = Int(p.GetInt64("audio-out-params/channel-count")),
                AudioOutputFormat = p.GetString("audio-out-params/format"),
                AudioDevice = p.GetString("current-ao")?.ToUpperInvariant(),
                VideoBitrate = p.GetDouble("video-bitrate"),
                AudioBitrate = p.GetDouble("audio-bitrate"),
                BufferedSeconds = p.GetDouble("demuxer-cache-duration"),
                NetworkBytesPerSecond = p.GetDouble("cache-speed"),
            };
        }
        catch (Exception ex) when (ex is MpvException or ObjectDisposedException)
        {
            return new EngineStats();
        }
    }

    private static int? Int(long? value) => value is { } v and >= int.MinValue and <= int.MaxValue ? (int)v : null;

    public bool IsBuffered(double playerSeconds)
    {
        try
        {
            string? json = Player.GetString("demuxer-cache-state");
            if (string.IsNullOrEmpty(json))
            {
                return false;
            }

            using var doc = System.Text.Json.JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("seekable-ranges", out var ranges))
            {
                return false;
            }

            foreach (var range in ranges.EnumerateArray())
            {
                if (range.TryGetProperty("start", out var a) && range.TryGetProperty("end", out var b) &&
                    playerSeconds >= a.GetDouble() && playerSeconds <= b.GetDouble())
                {
                    return true;
                }
            }
        }
        catch (Exception ex) when (ex is MpvException or ObjectDisposedException or System.Text.Json.JsonException or InvalidOperationException)
        {
        }

        return false;
    }

    public event EventHandler? Started;

    public event EventHandler? EndOfMedia;

    public event EventHandler<string>? Failed;

    public event EventHandler<bool>? PausedChanged;

    /// <summary>Raised on every time-pos update (player seconds).</summary>
    public event EventHandler<double>? PositionChanged;

    public event EventHandler<bool>? BufferingChanged;

    public void Load(Uri url, double playerStartSeconds)
    {
        _subtitleBaseDelay = 0;
        lock (_lock)
        {
            _fileLoaded = false;
            _endRaised = false;
            _pending.Clear();
        }

        Player.Load(url, startSeconds: playerStartSeconds);
    }

    public void SetPaused(bool paused) => Player.SetProperty("pause", paused);

    public void Seek(double playerSeconds) =>
        Player.CommandAsync("seek", Math.Max(0, playerSeconds).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture), "absolute");

    public void SelectAudioOrdinal(int ordinal) => WhenLoaded(() =>
    {
        // Silo numbers audio streams in file order; mpv's ff-index keeps that order.
        MpvTrack? track = Player.GetTracks()
            .Where(t => t.Type == "audio" && !t.IsExternal)
            .OrderBy(t => t.FfIndex ?? t.Id)
            .ElementAtOrDefault(ordinal);
        if (track is not null)
        {
            Player.SetProperty("aid", track.Id.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
    });

    public void SelectEmbeddedSubtitle(int ffmpegStreamIndex) => WhenLoaded(() =>
    {
        MpvTrack? track = Player.GetTracks().FirstOrDefault(t => t.Type == "sub" && t.FfIndex == ffmpegStreamIndex);
        if (track is not null)
        {
            Player.SetProperty("sid", track.Id.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
    });

    /// <summary>The viewer's subtitle sync adjustment in seconds (positive = later).</summary>
    public double SubtitleOffset
    {
        get => _subtitleUserDelay;
        set
        {
            _subtitleUserDelay = Math.Clamp(value, -30, 30);
            Player.SetProperty("sub-delay", _subtitleBaseDelay + _subtitleUserDelay);
        }
    }

    /// <summary>The viewer's audio sync adjustment in seconds (positive = later).</summary>
    public double AudioOffset
    {
        get => Player.GetDouble("audio-delay") ?? 0;
        set => Player.SetProperty("audio-delay", Math.Clamp(value, -10, 10));
    }

    /// <summary>Applies mpv properties one by one; a property this mpv build lacks is skipped and reported.</summary>
    public IReadOnlyList<string> Apply(IEnumerable<KeyValuePair<string, string>> properties)
    {
        ArgumentNullException.ThrowIfNull(properties);
        var skipped = new List<string>();
        foreach (KeyValuePair<string, string> p in properties)
        {
            try
            {
                Player.SetProperty(p.Key, p.Value);
            }
            catch (MpvException)
            {
                skipped.Add(p.Key);
            }
        }

        return skipped;
    }

    public void AddSubtitleFile(string path, string? title, string? language, double delaySeconds) => WhenLoaded(() =>
    {
        _subtitleBaseDelay = delaySeconds;
        Player.SetProperty("sub-delay", _subtitleBaseDelay + _subtitleUserDelay);
        Player.Command("sub-add", path, "select", title ?? "Subtitles", language ?? string.Empty);
    });

    public void SubtitlesOff() => WhenLoaded(() => Player.SetProperty("sid", "no"));

    public void Unload()
    {
        lock (_lock)
        {
            _pending.Clear();
            _fileLoaded = false;
        }

        Player.CommandAsync("stop");
    }

    public void Dispose()
    {
        Player.FileLoaded -= OnFileLoaded;
        Player.PlaybackRestarted -= OnRestarted;
        Player.EndFile -= OnEndFile;
        Player.PropertyChanged -= OnPropertyChanged;
    }

    private void WhenLoaded(Action action)
    {
        lock (_lock)
        {
            if (!_fileLoaded)
            {
                _pending.Add(action);
                return;
            }
        }

        action();
    }

    private void OnFileLoaded(object? sender, EventArgs e)
    {
        List<Action> pending;
        lock (_lock)
        {
            _fileLoaded = true;
            pending = [.. _pending];
            _pending.Clear();
        }

        foreach (Action action in pending)
        {
            action();
        }
    }

    private void OnRestarted(object? sender, EventArgs e) => Started?.Invoke(this, EventArgs.Empty);

    private void OnEndFile(object? sender, MpvEndFileEventArgs e)
    {
        if (e.Reason == MpvEndFileReason.Error)
        {
            Failed?.Invoke(this, e.ErrorText ?? "The stream could not be played.");
        }
    }

    private void OnPropertyChanged(object? sender, MpvPropertyChangedEventArgs e)
    {
        switch (e.Name)
        {
            case MpvProperties.TimePosition when e.Value is double t:
                _position = t;
                PositionChanged?.Invoke(this, t);
                break;
            case MpvProperties.Pause when e.Value is bool p:
                _paused = p;
                PausedChanged?.Invoke(this, p);
                break;
            case MpvProperties.PausedForCache when e.Value is bool b:
                IsBuffering = b;
                BufferingChanged?.Invoke(this, b);
                break;
            case MpvProperties.EofReached when e.Value is true:
                bool raise;
                lock (_lock)
                {
                    raise = !_endRaised && _fileLoaded;
                    _endRaised = true;
                }

                if (raise)
                {
                    EndOfMedia?.Invoke(this, EventArgs.Empty);
                }

                break;
        }
    }
}
