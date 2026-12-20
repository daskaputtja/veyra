using System.Globalization;

namespace Veyra.Core.Playback;

/// <summary>Live figures from the video engine for the playback info panel. Any value may be unknown.</summary>
public sealed record EngineStats
{
    public string? Engine { get; init; }

    public string? VideoCodec { get; init; }

    public string? AudioCodec { get; init; }

    public int? VideoWidth { get; init; }

    public int? VideoHeight { get; init; }

    public int? WindowWidth { get; init; }

    public int? WindowHeight { get; init; }

    public string? HardwareDecoder { get; init; }

    public double? SourceFps { get; init; }

    public double? DisplayFps { get; init; }

    public long? DroppedFrames { get; init; }

    public long? DecoderDroppedFrames { get; init; }

    public long? DelayedFrames { get; init; }

    public string? OutputPrimaries { get; init; }

    public string? OutputTransfer { get; init; }

    public string? PixelFormat { get; init; }

    public int? AudioSampleRate { get; init; }

    public int? AudioChannels { get; init; }

    public string? AudioOutputFormat { get; init; }

    public string? AudioDevice { get; init; }

    public double? VideoBitrate { get; init; }

    public double? AudioBitrate { get; init; }

    public double? BufferedSeconds { get; init; }

    public double? NetworkBytesPerSecond { get; init; }
}

public sealed record InfoRow(string Label, string Value);

public sealed record InfoSection(string Title, IReadOnlyList<InfoRow> Rows);

/// <summary>Builds the player's "Playback info" panel from the server's plan, the file, and the engine's live figures.</summary>
public static class PlaybackInfo
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static IReadOnlyList<InfoSection> Build(PlaybackPlan? plan, WatchFileVersion? file, EngineStats? live)
    {
        var sections = new List<InfoSection>();
        PlaybackSource? src = plan?.Source;
        EffectiveRecipeV3? recipe = plan?.EffectiveRecipe;
        bool direct = plan?.IsDirect == true;

        // Player
        var player = new List<InfoRow>();
        Add(player, "Player", live?.Engine ?? "mpv");
        if (plan is not null)
        {
            Add(player, "Play method", plan.DeliveryLabel);
            Add(player, "Why", Reason(plan.DecisionReason));
            Add(player, "Stream type", StreamType(plan));
            Add(player, "Protocol", Uri.TryCreate(plan.Stream.Url, UriKind.Absolute, out Uri? u) && (u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeHttp)
                ? u.Scheme.ToUpperInvariant()
                : null);
            Add(player, "Quality", plan.ActiveQuality is { Length: > 0 } q && q != "auto" ? q : null);
            foreach (DegradationWarningV3 w in plan.DegradationWarnings)
            {
                Add(player, "Note", w.Message);
            }
        }

        Section(sections, "Player", player);

        // Video (what is on screen now)
        var video = new List<InfoRow>();
        if (live is not null)
        {
            Add(video, "Player dimensions", Size(live.WindowWidth, live.WindowHeight));
            Add(video, "Video resolution", Size(live.VideoWidth, live.VideoHeight));
            Add(video, "Decoder", live.HardwareDecoder is { Length: > 0 } hw && hw != "no" ? $"Hardware ({hw})" : live.VideoCodec is null ? null : "Software");
            Add(video, "Frame rate", Fps(live.SourceFps) is { } fps
                ? live.DisplayFps is { } display ? $"{fps} on a {display.ToString("0.###", Inv)} Hz display" : fps
                : null);
            Add(video, "Output", Output(live.OutputPrimaries, live.OutputTransfer));
            Add(video, "Dropped frames", Count(Sum(live.DroppedFrames, live.DecoderDroppedFrames)));
            Add(video, "Delayed frames", Count(live.DelayedFrames));
        }

        Section(sections, "Video", video);

        // What the server is sending
        var stream = new List<InfoRow>();
        string? streamVideo = live?.VideoCodec ?? recipe?.VideoCodec;
        string? streamAudio = live?.AudioCodec ?? recipe?.AudioCodec;
        Add(stream, "Video codec", Codec(streamVideo, src?.VideoCodec, direct));
        Add(stream, "Audio codec", Codec(streamAudio, src?.AudioCodec, direct));
        if (!direct && recipe is not null)
        {
            Add(stream, "Stream resolution", Size(recipe.Width, recipe.Height));
            Add(stream, "Stream bitrate", Mbps(recipe.BitrateKbps));
        }

        if (live is not null)
        {
            Add(stream, "Audio output", AudioOut(live));
            Add(stream, "Current bitrate", Mbps(Sum(live.VideoBitrate, live.AudioBitrate) is { } bps ? (int)(bps / 1000) : null));
            Add(stream, "Buffered", live.BufferedSeconds is { } b ? $"{b.ToString("0", Inv)} s" : null);
            Add(stream, "Download speed", live.NetworkBytesPerSecond is { } nbps and > 0 ? Mbps((int)(nbps * 8 / 1000)) : null);
        }

        Section(sections, "Playback stream", stream);

        // The file on the server
        var source = new List<InfoRow>();
        Add(source, "Container", Upper(src?.Container ?? file?.Container));
        Add(source, "Bitrate", Mbps(src?.BitrateKbps ?? (file is { Bitrate: > 0 } f ? (int)(f.Bitrate / 1000) : null)));
        Add(source, "Video codec", VideoDetail(src) ?? Upper(file?.CodecVideo));
        Add(source, "Resolution", Size(src?.Width, src?.Height) ?? file?.Resolution);
        Add(source, "Frame rate", Fps(src?.FrameRate));
        Add(source, "Video range", Range(src) ?? (file?.Hdr == true ? "HDR" : null));
        Add(source, "Bit depth", src?.BitDepth is { } bd ? $"{bd}-bit" : null);
        Add(source, "Colour range", src?.ColorRange?.ToLowerInvariant() switch
        {
            null or "" => null,
            "tv" or "limited" or "mpeg" => "Limited (TV)",
            "pc" or "full" or "jpeg" => "Full (PC)",
            var other => Title(other),
        });
        Add(source, "Audio codec", src?.AudioCodec is { } ac ? $"{CodecName(ac)} {src.AudioLayout ?? Channels(src.AudioChannels)}".Trim() : Upper(file?.CodecAudio));
        Add(source, "Audio channels", src?.AudioChannels?.ToString(Inv));
        if (live?.AudioSampleRate is { } rate && direct)
        {
            Add(source, "Audio sample rate", $"{rate.ToString("N0", Inv)} Hz");
        }

        Add(source, "Edition", file?.EditionRaw);
        if (file is not null)
        {
            // So "why is there no Skip Intro button?" has an answer: the server found no markers for this file.
            string[] kinds = [.. file.AllMarkers().Select(m => m.Kind).Distinct()];
            Add(source, "Skip markers", kinds.Length == 0 ? "None found by the server" : Title(string.Join(", ", kinds)));
        }
        Section(sections, "Source file", source);
        return sections;
    }

    /// <summary>Plain English for the server's decision codes; unknown codes are shown tidied up.</summary>
    public static string? Reason(string? code) => code switch
    {
        null or "" => null,
        "validated_original_playback" => "The original file plays as is",
        "client_managed_dynamic_range" => "Original file; Veyra handles HDR",
        "client_dv7_to_dv81" => "Dolby Vision 7 played as 8.1",
        "client_dv7_to_hdr10" => "Dolby Vision 7 played as HDR10",
        "client_dv8_base_layer" => "Dolby Vision base layer",
        "audio_adaptation" => "Audio converted for this device",
        "surround_bitstream_conversion" => "Surround audio converted",
        "container_normalization" => "Container rewrapped",
        "hls_packaging_required" => "Repackaged for streaming",
        "subtitle_burn_in_required" => "Subtitles burned into the picture",
        "quality_bandwidth_cap" => "Quality limited by bandwidth",
        "copy_routes_exhausted" => "This file can't be streamed as is",
        _ => Title(code.Replace('_', ' ')),
    };

    private static string? StreamType(PlaybackPlan plan) => plan.Delivery switch
    {
        "original_http" => "Original file",
        "server_remux_progressive" => "Progressive",
        _ when plan.Delivery.EndsWith("_hls", StringComparison.Ordinal) => "HLS",
        _ => plan.Stream.Protocol is { Length: > 0 } p ? p.ToUpperInvariant() : null,
    };

    private static string? Codec(string? streaming, string? sourceCodec, bool direct)
    {
        if (streaming is null)
        {
            return null;
        }

        string name = CodecName(streaming);
        bool converted = !direct && sourceCodec is not null && !SameCodec(streaming, sourceCodec);
        return converted ? $"{name} (transcoded)" : name;
    }

    private static bool SameCodec(string a, string b) => Family(a) == Family(b);

    private static string Family(string codec) => codec.ToLowerInvariant() switch
    {
        "h265" or "hevc" => "hevc",
        "h264" or "avc" or "avc1" => "h264",
        "dca" or "dts" or "dts-hd" or "dtshd" => "dts",
        "mlp" or "truehd" => "truehd",
        "wmv3" or "vc1" => "vc1",
        var c => c,
    };

    /// <summary>Display names for codec identifiers from the server and from mpv.</summary>
    public static string CodecName(string codec)
    {
        ArgumentNullException.ThrowIfNull(codec);
        return codec.ToLowerInvariant() switch
        {
            "h264" or "avc" or "avc1" => "H.264",
            "hevc" or "h265" => "HEVC",
            "av1" => "AV1",
            "vp9" => "VP9",
            "vc1" => "VC-1",
            "wmv3" => "VC-1 (WMV3)",
            "mpeg2video" => "MPEG-2",
            "mpeg4" => "MPEG-4",
            "aac" => "AAC",
            "ac3" => "Dolby Digital",
            "eac3" => "Dolby Digital Plus",
            "truehd" or "mlp" => "TrueHD",
            "dts" or "dca" => "DTS",
            "dts-hd" or "dtshd" => "DTS-HD",
            "flac" => "FLAC",
            "opus" => "Opus",
            "mp3" => "MP3",
            "pcm_s16le" or "pcm_s24le" or "pcm_s32le" => "PCM",
            var other => other.ToUpperInvariant(),
        };
    }

    private static string? VideoDetail(PlaybackSource? src)
    {
        if (src?.VideoCodec is not { } codec)
        {
            return null;
        }

        string name = CodecName(codec);
        return src.VideoProfile is { Length: > 0 } profile ? $"{name} {Title(profile)}" : name;
    }

    private static string? Range(PlaybackSource? src)
    {
        if (src?.DynamicRange is not { Length: > 0 } dr)
        {
            return null;
        }

        string label = dr.ToLowerInvariant() switch
        {
            "sdr" => "SDR",
            "hdr10" => "HDR10",
            "hlg" => "HLG",
            "dolby_vision" or "dv" or "dovi" => "Dolby Vision",
            var other => other.Replace('_', ' ').ToUpperInvariant(),
        };
        if (src.DolbyVisionProfile is { } dv)
        {
            label += $" (profile {dv})";
        }

        return src.Hdr10Plus && !label.Contains("10+", StringComparison.Ordinal) ? label + ", HDR10+" : label;
    }

    private static string? Output(string? primaries, string? transfer)
    {
        if (transfer is null)
        {
            return null;
        }

        string t = transfer.ToLowerInvariant();
        string kind = t is "pq" or "hlg" ? (t == "pq" ? "HDR (PQ)" : "HDR (HLG)") : "SDR";
        return primaries is { Length: > 0 } p ? $"{kind}, {p.ToUpperInvariant()}" : kind;
    }

    private static string? AudioOut(EngineStats live)
    {
        string? format = live.AudioOutputFormat;
        bool passthrough = format is not null && format.StartsWith("spdif", StringComparison.OrdinalIgnoreCase);
        string? channels = live.AudioChannels is { } c ? Channels(c) : null;
        string? head = passthrough ? $"Passthrough ({format![6..].ToUpperInvariant()})" : channels is null ? null : $"Decoded, {channels}";
        return head is null ? null : live.AudioDevice is { Length: > 0 } dev ? $"{head} via {dev}" : head;
    }

    private static string? Channels(int? channels) => channels switch
    {
        null => null,
        1 => "mono",
        2 => "stereo",
        6 => "5.1",
        8 => "7.1",
        var c => $"{c} channels",
    };

    private static string? Size(int? w, int? h) => w is > 0 && h is > 0 ? $"{w}×{h}" : null;

    private static string? Mbps(int? kbps) => kbps is > 0 ? $"{(kbps.Value / 1000.0).ToString("0.0", Inv)} Mbps" : null;

    private static string? Fps(double? fps) => fps is > 0 ? $"{fps.Value.ToString("0.###", Inv)} fps" : null;

    private static string? Count(long? n) => n?.ToString("N0", Inv);

    private static long? Sum(long? a, long? b) => a is null && b is null ? null : (a ?? 0) + (b ?? 0);

    private static double? Sum(double? a, double? b) => a is null && b is null ? null : (a ?? 0) + (b ?? 0);

    private static string? Upper(string? s) => string.IsNullOrEmpty(s) ? null : s.ToUpperInvariant();

    private static string Title(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];

    private static void Add(List<InfoRow> rows, string label, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            rows.Add(new InfoRow(label, value));
        }
    }

    private static void Section(List<InfoSection> sections, string title, List<InfoRow> rows)
    {
        if (rows.Count > 0)
        {
            sections.Add(new InfoSection(title, rows));
        }
    }
}
