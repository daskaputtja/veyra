using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using Veyra.Mpv.Native;

namespace Veyra.Mpv;

/// <summary>
/// A managed wrapper over one libmpv instance. Events are raised on a dedicated
/// background thread; UI consumers must marshal to their dispatcher.
/// </summary>
public sealed unsafe class MpvPlayer : IDisposable
{
    private readonly IntPtr _ctx;
    private readonly Thread _eventThread;
    private readonly Dictionary<ulong, string> _observed = [];
    private volatile bool _disposed;

    private MpvPlayer(IntPtr ctx)
    {
        _ctx = ctx;
        _eventThread = new Thread(EventLoop) { IsBackground = true, Name = "mpv-events" };
    }

    /// <summary>Raised when a file has been opened and its tracks are known.</summary>
    public event EventHandler? FileLoaded;

    /// <summary>Raised when playback of the current file ends, with the reason.</summary>
    public event EventHandler<MpvEndFileEventArgs>? EndFile;

    /// <summary>Raised after a seek completes or playback (re)starts.</summary>
    public event EventHandler? PlaybackRestarted;

    /// <summary>Raised when an observed property changes.</summary>
    public event EventHandler<MpvPropertyChangedEventArgs>? PropertyChanged;

    /// <summary>Raised for mpv log lines at or above the requested level.</summary>
    public event EventHandler<MpvLogEventArgs>? Log;

    /// <summary>Raised once when the mpv core shuts down.</summary>
    public event EventHandler? Shutdown;

    /// <summary>The libmpv client API version as (major, minor).</summary>
    public static (int Major, int Minor) ClientApiVersion
    {
        get
        {
            MpvNative.EnsureLoaded();
            ulong v = MpvNative.ClientApiVersion();
            return ((int)(v >> 16), (int)(v & 0xFFFF));
        }
    }

    /// <summary>
    /// Creates and initialises an mpv core. Options that must exist before
    /// initialisation (such as <c>wid</c>, <c>vo</c>, <c>gpu-api</c>) belong in <paramref name="options"/>.
    /// </summary>
    public static MpvPlayer Create(MpvPlayerOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        MpvNative.EnsureLoaded();

        IntPtr ctx = MpvNative.Create();
        if (ctx == IntPtr.Zero)
        {
            throw new MpvException("mpv_create failed.", -1);
        }

        var player = new MpvPlayer(ctx);
        try
        {
            foreach (KeyValuePair<string, string> option in options.ToOptionList())
            {
                int result = MpvNative.SetOptionString(ctx, option.Key, option.Value);
                if (result < 0)
                {
                    throw new MpvException($"Setting option '{option.Key}' failed: {ErrorText(result)}", result);
                }
            }

            Check(MpvNative.Initialize(ctx), "mpv_initialize");
            if (options.LogLevel is { } level)
            {
                Check(MpvNative.RequestLogMessages(ctx, level), "mpv_request_log_messages");
            }

            player.ObserveDefaults();
            player._eventThread.Start();
            return player;
        }
        catch
        {
            MpvNative.TerminateDestroy(ctx);
            throw;
        }
    }

    /// <summary>Starts observing a property; changes arrive through <see cref="PropertyChanged"/>.</summary>
    public void Observe(string property, MpvPropertyFormat format)
    {
        ThrowIfDisposed();
        ulong id;
        lock (_observed)
        {
            id = (ulong)_observed.Count + 1;
            _observed[id] = property;
        }

        Check(MpvNative.ObserveProperty(_ctx, id, property, (MpvFormat)format), $"observe {property}");
    }

    /// <summary>Runs an mpv command synchronously, e.g. <c>Command("seek", "10", "relative")</c>.</summary>
    public void Command(params string[] args)
    {
        ThrowIfDisposed();
        int result = WithArgs(args, argv => MpvNative.Command(_ctx, argv));
        Check(result, $"command {args.FirstOrDefault()}");
    }

    /// <summary>Runs an mpv command without blocking the caller.</summary>
    public void CommandAsync(params string[] args)
    {
        ThrowIfDisposed();
        int result = WithArgs(args, argv => MpvNative.CommandAsync(_ctx, 0, argv));
        Check(result, $"command_async {args.FirstOrDefault()}");
    }

    public void SetProperty(string name, string value)
    {
        ThrowIfDisposed();
        Check(MpvNative.SetPropertyString(_ctx, name, value), $"set {name}");
    }

    public void SetProperty(string name, bool value)
    {
        ThrowIfDisposed();
        int flag = value ? 1 : 0;
        Check(MpvNative.SetProperty(_ctx, name, MpvFormat.Flag, &flag), $"set {name}");
    }

    public void SetProperty(string name, double value)
    {
        ThrowIfDisposed();
        Check(MpvNative.SetProperty(_ctx, name, MpvFormat.Double, &value), $"set {name}");
    }

    public void SetProperty(string name, long value)
    {
        ThrowIfDisposed();
        Check(MpvNative.SetProperty(_ctx, name, MpvFormat.Int64, &value), $"set {name}");
    }

    /// <summary>Reads a property as a string, or null when it is unavailable.</summary>
    public string? GetString(string name)
    {
        ThrowIfDisposed();
        IntPtr ptr = MpvNative.GetPropertyString(_ctx, name);
        if (ptr == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            return Marshal.PtrToStringUTF8(ptr);
        }
        finally
        {
            MpvNative.Free(ptr);
        }
    }

    public double? GetDouble(string name)
    {
        ThrowIfDisposed();
        double value;
        return MpvNative.GetProperty(_ctx, name, MpvFormat.Double, &value) >= 0 ? value : null;
    }

    public bool? GetFlag(string name)
    {
        ThrowIfDisposed();
        int value;
        return MpvNative.GetProperty(_ctx, name, MpvFormat.Flag, &value) >= 0 ? value != 0 : null;
    }

    public long? GetInt64(string name)
    {
        ThrowIfDisposed();
        long value;
        return MpvNative.GetProperty(_ctx, name, MpvFormat.Int64, &value) >= 0 ? value : null;
    }

    /// <summary>
    /// Opens a URL. HTTP headers (for example Authorization) are applied to this and
    /// later network requests, including HLS segments. <paramref name="startSeconds"/> resumes.
    /// </summary>
    public void Load(Uri url, IReadOnlyDictionary<string, string>? httpHeaders = null, double startSeconds = 0)
    {
        ArgumentNullException.ThrowIfNull(url);
        ThrowIfDisposed();

        SetProperty("http-header-fields", FormatHeaders(httpHeaders));
        SetProperty("start", startSeconds > 0
            ? startSeconds.ToString("0.###", CultureInfo.InvariantCulture)
            : "none");
        Command("loadfile", url.AbsoluteUri, "replace");
    }

    /// <summary>The current track list, parsed from mpv's <c>track-list</c> property.</summary>
    public IReadOnlyList<MpvTrack> GetTracks() => MpvTrack.ParseList(GetString("track-list"));

    /// <summary>The current chapter list, parsed from mpv's <c>chapter-list</c> property.</summary>
    public IReadOnlyList<MpvChapter> GetChapters() => MpvChapter.ParseList(GetString("chapter-list"));

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        MpvNative.Wakeup(_ctx);
        if (Thread.CurrentThread != _eventThread && _eventThread.IsAlive)
        {
            _eventThread.Join(TimeSpan.FromSeconds(2));
        }

        MpvNative.TerminateDestroy(_ctx);
    }

    internal static string FormatHeaders(IReadOnlyDictionary<string, string>? headers)
    {
        if (headers is null || headers.Count == 0)
        {
            return string.Empty;
        }

        // mpv's string-list option uses commas as separators; escape any in values.
        return string.Join(",", headers.Select(h =>
        {
            if (h.Key.Contains(':', StringComparison.Ordinal) || h.Key.Contains('\n', StringComparison.Ordinal))
            {
                throw new ArgumentException($"Invalid HTTP header name '{h.Key}'.", nameof(headers));
            }

            return $"{h.Key}: {h.Value}".Replace(",", "\\,", StringComparison.Ordinal);
        }));
    }

    private void ObserveDefaults()
    {
        Observe(MpvProperties.TimePosition, MpvPropertyFormat.Double);
        Observe(MpvProperties.Duration, MpvPropertyFormat.Double);
        Observe(MpvProperties.Pause, MpvPropertyFormat.Flag);
        Observe(MpvProperties.PausedForCache, MpvPropertyFormat.Flag);
        Observe(MpvProperties.CoreIdle, MpvPropertyFormat.Flag);
        Observe(MpvProperties.EofReached, MpvPropertyFormat.Flag);
        Observe(MpvProperties.CacheBufferingState, MpvPropertyFormat.Int64);
        Observe(MpvProperties.DemuxerCacheTime, MpvPropertyFormat.Double);
        Observe(MpvProperties.Volume, MpvPropertyFormat.Double);
        Observe(MpvProperties.Mute, MpvPropertyFormat.Flag);
        Observe(MpvProperties.Speed, MpvPropertyFormat.Double);
        Observe(MpvProperties.TrackList, MpvPropertyFormat.None);
        Observe(MpvProperties.ChapterList, MpvPropertyFormat.None);
        Observe(MpvProperties.AudioId, MpvPropertyFormat.String);
        Observe(MpvProperties.SubtitleId, MpvPropertyFormat.String);
    }

    private void EventLoop()
    {
        while (!_disposed)
        {
            MpvEvent* ev = MpvNative.WaitEvent(_ctx, -1);
            if (_disposed)
            {
                return;
            }

            try
            {
                if (!Dispatch(ev))
                {
                    return;
                }
            }
#pragma warning disable CA1031 // A handler failure must not kill the event loop.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                Log?.Invoke(this, new MpvLogEventArgs("veyra", "error", $"Event handler failed: {ex}"));
            }
        }
    }

    private bool Dispatch(MpvEvent* ev)
    {
        switch (ev->EventId)
        {
            case MpvEventId.None:
                return true;
            case MpvEventId.Shutdown:
                Shutdown?.Invoke(this, EventArgs.Empty);
                return false;
            case MpvEventId.FileLoaded:
                FileLoaded?.Invoke(this, EventArgs.Empty);
                return true;
            case MpvEventId.PlaybackRestart:
                PlaybackRestarted?.Invoke(this, EventArgs.Empty);
                return true;
            case MpvEventId.EndFile:
                var end = *(MpvEventEndFile*)ev->Data;
                EndFile?.Invoke(this, new MpvEndFileEventArgs((MpvEndFileReason)end.Reason, end.Error,
                    end.Error < 0 ? ErrorText(end.Error) : null));
                return true;
            case MpvEventId.LogMessage:
                var log = *(MpvEventLogMessage*)ev->Data;
                Log?.Invoke(this, new MpvLogEventArgs(
                    Marshal.PtrToStringUTF8(log.Prefix) ?? string.Empty,
                    Marshal.PtrToStringUTF8(log.Level) ?? string.Empty,
                    (Marshal.PtrToStringUTF8(log.Text) ?? string.Empty).TrimEnd('\n')));
                return true;
            case MpvEventId.PropertyChange:
                RaiseProperty(*(MpvEventProperty*)ev->Data);
                return true;
            default:
                return true;
        }
    }

    private void RaiseProperty(MpvEventProperty prop)
    {
        string name = Marshal.PtrToStringUTF8(prop.Name) ?? string.Empty;
        object? value = prop.Format switch
        {
            MpvFormat.Double => *(double*)prop.Data,
            MpvFormat.Flag => *(int*)prop.Data != 0,
            MpvFormat.Int64 => *(long*)prop.Data,
            MpvFormat.String => Marshal.PtrToStringUTF8(*(IntPtr*)prop.Data),
            _ => null,
        };
        PropertyChanged?.Invoke(this, new MpvPropertyChangedEventArgs(name, value));
    }

    private delegate int ArgvCall(IntPtr* argv);

    private static int WithArgs(string[] args, ArgvCall call)
    {
        var handles = new IntPtr[args.Length + 1];
        try
        {
            for (int i = 0; i < args.Length; i++)
            {
                handles[i] = Marshal.StringToCoTaskMemUTF8(args[i]);
            }

            fixed (IntPtr* argv = handles)
            {
                return call(argv);
            }
        }
        finally
        {
            foreach (IntPtr h in handles)
            {
                if (h != IntPtr.Zero)
                {
                    Marshal.FreeCoTaskMem(h);
                }
            }
        }
    }

    private static void Check(int result, string what)
    {
        if (result < 0)
        {
            throw new MpvException($"{what} failed: {ErrorText(result)}", result);
        }
    }

    private static string ErrorText(int error) =>
        Marshal.PtrToStringUTF8(MpvNative.ErrorString(error)) ?? $"error {error}";

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);
}

/// <summary>Property formats for <see cref="MpvPlayer.Observe"/>.</summary>
public enum MpvPropertyFormat
{
    None = 0,
    String = 1,
    Flag = 3,
    Int64 = 4,
    Double = 5,
}

public enum MpvEndFileReason
{
    Eof = 0,
    Stop = 2,
    Quit = 3,
    Error = 4,
    Redirect = 5,
}

/// <summary>Names of the mpv properties the player observes by default.</summary>
public static class MpvProperties
{
    public const string TimePosition = "time-pos";
    public const string Duration = "duration";
    public const string Pause = "pause";
    public const string PausedForCache = "paused-for-cache";
    public const string CoreIdle = "core-idle";
    public const string EofReached = "eof-reached";
    public const string CacheBufferingState = "cache-buffering-state";
    public const string DemuxerCacheTime = "demuxer-cache-time";
    public const string Volume = "volume";
    public const string Mute = "mute";
    public const string Speed = "speed";
    public const string TrackList = "track-list";
    public const string ChapterList = "chapter-list";
    public const string AudioId = "aid";
    public const string SubtitleId = "sid";
}

public sealed class MpvPropertyChangedEventArgs(string name, object? value) : EventArgs
{
    public string Name { get; } = name;
    public object? Value { get; } = value;
}

public sealed class MpvEndFileEventArgs(MpvEndFileReason reason, int errorCode, string? errorText) : EventArgs
{
    public MpvEndFileReason Reason { get; } = reason;
    public int ErrorCode { get; } = errorCode;
    public string? ErrorText { get; } = errorText;
}

public sealed class MpvLogEventArgs(string prefix, string level, string text) : EventArgs
{
    public string Prefix { get; } = prefix;
    public string Level { get; } = level;
    public string Text { get; } = text;
}

public sealed class MpvException(string message, int errorCode) : Exception(message)
{
    public int ErrorCode { get; } = errorCode;
}

/// <summary>One entry of mpv's <c>track-list</c>.</summary>
public sealed record MpvTrack(
    long Id,
    string Type,
    string? Title,
    string? Language,
    string? Codec,
    bool IsDefault,
    bool IsForced,
    bool IsExternal,
    bool IsSelected,
    long? FfIndex)
{
    public static IReadOnlyList<MpvTrack> ParseList(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        using var doc = JsonDocument.Parse(json);
        var tracks = new List<MpvTrack>();
        foreach (JsonElement t in doc.RootElement.EnumerateArray())
        {
            tracks.Add(new MpvTrack(
                t.GetProperty("id").GetInt64(),
                Str(t, "type") ?? "unknown",
                Str(t, "title"),
                Str(t, "lang"),
                Str(t, "codec"),
                Bool(t, "default"),
                Bool(t, "forced"),
                Bool(t, "external"),
                Bool(t, "selected"),
                t.TryGetProperty("ff-index", out JsonElement ff) && ff.ValueKind == JsonValueKind.Number
                    ? ff.GetInt64()
                    : null));
        }

        return tracks;
    }

    internal static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    internal static bool Bool(JsonElement e, string name) =>
        e.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.True;
}

/// <summary>One entry of mpv's <c>chapter-list</c>.</summary>
public sealed record MpvChapter(double Time, string? Title)
{
    public static IReadOnlyList<MpvChapter> ParseList(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.EnumerateArray()
            .Select(c => new MpvChapter(c.GetProperty("time").GetDouble(), MpvTrack.Str(c, "title")))
            .ToList();
    }
}

/// <summary>Options applied before mpv initialises.</summary>
public sealed class MpvPlayerOptions
{
    /// <summary>Native window handle to render into (HWND on Windows). Null for no embedding.</summary>
    public long? WindowHandle { get; init; }

    /// <summary>Video output, e.g. <c>gpu-next</c>, or <c>null</c> for headless tests.</summary>
    public string VideoOutput { get; init; } = "gpu-next";

    /// <summary>Audio output, e.g. <c>wasapi</c>, or <c>null</c> for headless tests.</summary>
    public string? AudioOutput { get; init; }

    /// <summary>Hardware decoding mode. <c>auto-safe</c> picks D3D11VA/NVDEC where it is known to work.</summary>
    public string HardwareDecoding { get; init; } = "auto-safe";

    /// <summary>Minimum mpv log level to forward, e.g. <c>info</c>; null disables log forwarding.</summary>
    public string? LogLevel { get; init; } = "warn";

    /// <summary>Extra options applied last; they override the defaults above.</summary>
    public IDictionary<string, string> Extra { get; } = new Dictionary<string, string>(StringComparer.Ordinal);

    internal IEnumerable<KeyValuePair<string, string>> ToOptionList()
    {
        var options = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["vo"] = VideoOutput,
            ["hwdec"] = HardwareDecoding,
            // The app owns all UI: no mpv OSC, OSD bar, or default key bindings.
            ["osc"] = "no",
            ["osd-level"] = "0",
            ["input-default-bindings"] = "no",
            ["input-vo-keyboard"] = "no",
            ["input-cursor"] = "no",
            ["cursor-autohide"] = "no",
            ["terminal"] = "no",
            ["config"] = "no",
            ["idle"] = "yes",
            ["keep-open"] = "yes",
            ["force-window"] = WindowHandle is null ? "no" : "yes",
            ["ytdl"] = "no",
            ["sub-auto"] = "no",
            ["audio-file-auto"] = "no",
            ["cache"] = "yes",
            ["demuxer-max-bytes"] = "150MiB",
            ["demuxer-max-back-bytes"] = "50MiB",
            ["network-timeout"] = "30",
        };

        if (WindowHandle is { } wid)
        {
            options["wid"] = wid.ToString(CultureInfo.InvariantCulture);
        }

        if (AudioOutput is { } ao)
        {
            options["ao"] = ao;
        }

        foreach (KeyValuePair<string, string> extra in Extra)
        {
            options[extra.Key] = extra.Value;
        }

        return options;
    }
}
