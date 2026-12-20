namespace Veyra.Core.Playback;

/// <summary>The media engine the playback controller drives (mpv in the app; a fake in tests).</summary>
public interface IVideoEngine
{
    /// <summary>Player-time position in seconds.</summary>
    double Position { get; }

    bool IsPaused { get; }

    /// <summary>Raised when a loaded file starts rendering (after load or seek).</summary>
    event EventHandler? Started;

    /// <summary>Raised at the natural end of the media.</summary>
    event EventHandler? EndOfMedia;

    /// <summary>Raised when the engine cannot open or keep playing the stream.</summary>
    event EventHandler<string>? Failed;

    event EventHandler<bool>? PausedChanged;

    void Load(Uri url, double playerStartSeconds);

    void SetPaused(bool paused);

    void Seek(double playerSeconds);

    /// <summary>Selects the N-th (0-based) audio stream of the file.</summary>
    void SelectAudioOrdinal(int ordinal);

    /// <summary>Selects an embedded subtitle by its FFmpeg stream index.</summary>
    void SelectEmbeddedSubtitle(int ffmpegStreamIndex);

    /// <summary>Loads a subtitle file and selects it; <paramref name="delaySeconds"/> shifts its timing.</summary>
    void AddSubtitleFile(string path, string? title, string? language, double delaySeconds);

    void SubtitlesOff();

    void Unload();

    /// <summary>True while playback waits for data.</summary>
    bool IsStalled { get; }

    /// <summary>Playback speed (Watch Party uses tiny changes to stay in sync).</summary>
    void SetRate(double rate);

    /// <summary>True when <paramref name="playerSeconds"/> is already in the buffer (seeking there is instant).</summary>
    bool IsBuffered(double playerSeconds);
}
