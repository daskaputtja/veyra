namespace Veyra.Core.Playback;

/// <summary>Facts about this PC that shape the playback plan.</summary>
public sealed record DeviceEnvironment(
    string AppVersion,
    string? AppBuild,
    string AppChannel,
    string OsVersion,
    string? Manufacturer,
    string? Model,
    string? GpuName,
    string? MpvVersion,
    IReadOnlyList<string> HardwareVideoCodecs,
    bool DisplayHdrEnabled,
    string? DisplayId,
    string? AudioSinkType,
    string? AudioEndpointId);

/// <summary>
/// Builds the capability advertisement of Silo's playback protocol v3 for an mpv
/// (FFmpeg + libplacebo) player. The aim is direct play of the original file whenever
/// mpv can decode it: mpv tone-maps HDR/Dolby Vision itself, picks any audio track
/// itself and renders every subtitle format, so the server only adapts for bitrate caps.
/// </summary>
public static class DeviceProfile
{
    public static readonly IReadOnlyList<string> VideoCodecs =
        ["h264", "hevc", "av1", "vp9", "vp8", "mpeg2video", "mpeg4", "msmpeg4v3", "vc1", "wmv3", "mpeg1video", "theora"];

    public static readonly IReadOnlyList<string> AudioCodecs =
        ["aac", "ac3", "eac3", "truehd", "mlp", "dts", "dca", "dts-hd", "dtshd", "flac", "alac", "mp3", "mp2", "opus", "vorbis",
         "pcm", "pcm_s16le", "pcm_s24le", "pcm_f32le", "pcm_bluray", "wmav2", "wmapro"];

    public static readonly IReadOnlyList<string> Containers =
        ["mkv", "matroska", "webm", "mp4", "m4v", "mov", "avi", "ts", "mpegts", "m2ts", "mts", "mpeg", "vob", "flv", "ogg", "3gp", "wmv", "asf"];

    /// <summary>Protocol features Veyra implements; only those the server advertises are sent.</summary>
    public static readonly IReadOnlyList<string> ClientFeatures =
        ["playback_plan_v3", "playback_route_diagnostics", "seek_reanchor_v1", "output_change_v1", "direct_stream_resume_v1",
         "embedded_subtitles_v1", "subrip_sidecar_v1", "paused_timeout_v1", "plan_active_quality_v1"];

    public static IReadOnlyList<string> NegotiateFeatures(PlaybackCapabilities server)
    {
        ArgumentNullException.ThrowIfNull(server);
        return ClientFeatures.Where(server.Has).ToList();
    }

    public static object ClientCapabilities(DeviceEnvironment env)
    {
        ArgumentNullException.ThrowIfNull(env);
        return new
        {
            video_evidence = "declared",
            audio_evidence = "declared",
            codecs_video = VideoCodecs,
            codecs_video_hardware = env.HardwareVideoCodecs,
            codecs_audio = AudioCodecs,
            containers = Containers,
            max_resolution = "4320p",
            hdr = env.DisplayHdrEnabled,
            hdr_details = new { hdr10 = true, hdr10_plus = true, hlg = true, dolby_vision_profiles = Array.Empty<int>() },
        };
    }

    public static object PlaybackContext(DeviceEnvironment env)
    {
        ArgumentNullException.ThrowIfNull(env);
        bool hdr = env.DisplayHdrEnabled;
        var details = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!string.IsNullOrWhiteSpace(env.GpuName))
        {
            details["gpu"] = Clip(env.GpuName, 128);
        }

        if (!string.IsNullOrWhiteSpace(env.MpvVersion))
        {
            details["mpv"] = Clip(env.MpvVersion, 128);
        }

        object nativeEmbedded = new object[]
        {
            Native("mkv", "subrip", "ass", "ssa", "webvtt", "hdmv_pgs_subtitle", "dvd_subtitle", "dvb_subtitle"),
            Native("webm", "webvtt"),
            Native("mp4", "mov_text"),
            Native("ts", "hdmv_pgs_subtitle", "dvb_subtitle"),
            Native("m2ts", "hdmv_pgs_subtitle"),
        };

        var deliveries = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["original_http"] = new
            {
                enabled = true,
                supported_on_device = true,
                containers = Containers,
                video_codecs = VideoCodecs,
                audio_decode_codecs = AudioCodecs,
                audio_passthrough_codecs = Array.Empty<string>(),
                subtitles = new
                {
                    embedded_text = true,
                    sidecar_text = true,
                    ass_styling = true,
                    embedded_bitmap = true,
                    sidecar_bitmap = true,
                    font_attachments = true,
                    native_embedded = nativeEmbedded,
                },
                features = Array.Empty<string>(),
                auth_header_refresh = false,
                validated_claims = new[] { "client_managed_dynamic_range_v1", "client_selected_audio_track_v1" },
                transformations = Array.Empty<object>(),
            },
            ["progressive"] = Adapted(["mp4"], ["h264", "hevc", "av1", "vp9"], ["aac", "ac3", "eac3", "flac", "alac", "mp3", "opus"], []),
            ["hls"] = Adapted(["hls", "mpegts", "fmp4", "mp4"], ["h264", "hevc", "av1"], ["aac", "ac3", "eac3", "mp3"], ["hls_transport_marker_v1"]),
        };

        return new
        {
            protocol_version = 3,
            form_factor = "desktop",
            app_version = env.AppVersion,
            app_build = env.AppBuild,
            app_channel = env.AppChannel,
            device = new
            {
                platform = "windows",
                os_version = env.OsVersion,
                manufacturer = env.Manufacturer,
                model = env.Model,
                platform_details = details,
            },
            output = new
            {
                hdr_details = new { hdr10 = hdr, hdr10_plus = hdr, hlg = hdr, dolby_vision_profiles = Array.Empty<int>() },
                display = new
                {
                    hdr_evidence = "exact",
                    hdr_types = new { hdr10 = hdr, hdr10_plus = hdr, hlg = hdr, dolby_vision_profiles = Array.Empty<int>() },
                    display_id = env.DisplayId is null ? null : Clip(env.DisplayId, 64),
                },
                sink_type = env.AudioSinkType,
                output_context_id = OutputContextId(env),
            },
            deliveries,
        };
    }

    /// <summary>An opaque id that changes when the monitor, its HDR state or the audio device change.</summary>
    public static string OutputContextId(DeviceEnvironment env)
    {
        ArgumentNullException.ThrowIfNull(env);
        string raw = $"{env.DisplayId}|{env.DisplayHdrEnabled}|{env.AudioEndpointId}";
        byte[] hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(raw));
        return "out-" + Convert.ToHexStringLower(hash.AsSpan(0, 12));
    }

    private static object Native(string container, params string[] codecs) => new
    {
        container,
        codecs,
        track_identity = "ffmpeg_stream_index",
        ass_styling = true,
        font_attachments = true,
    };

    private static object Adapted(string[] containers, string[] video, string[] audio, string[] features) => new
    {
        enabled = true,
        supported_on_device = true,
        containers,
        video_codecs = video,
        audio_decode_codecs = audio,
        audio_passthrough_codecs = Array.Empty<string>(),
        subtitles = new
        {
            embedded_text = true,
            sidecar_text = true,
            ass_styling = true,
            embedded_bitmap = false,
            sidecar_bitmap = true,
            font_attachments = true,
        },
        features,
        auth_header_refresh = false,
        validated_claims = Array.Empty<string>(),
        transformations = Array.Empty<object>(),
    };

    private static string Clip(string value, int max) => value.Length <= max ? value : value[..max];
}
