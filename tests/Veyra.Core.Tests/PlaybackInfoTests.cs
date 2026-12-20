using Veyra.Core.Playback;
using Xunit;

namespace Veyra.Core.Tests;

public class PlaybackInfoTests
{
    private static PlaybackPlan Plan(string delivery, string reason, EffectiveRecipeV3? recipe = null) => new()
    {
        PlanId = "p",
        PlanAttemptKey = "k",
        Delivery = delivery,
        Stream = new StreamV3("https://silo.example/stream/1?st=x", "https", "mkv", null, "none", null),
        Timeline = new TimelineV3(0, 0, 0, 0, null, null, true, "none"),
        Subtitle = new SubtitleDecisionV3("off", null, null, null, []),
        DecisionReason = reason,
        EffectiveMediaFileId = "f1",
        EffectiveRecipe = recipe,
        Source = new PlaybackSource("f1", 5400, "mkv", "vc1", 1920, 1080, "sdr", "truehd", 6, "5.1", 18000)
        {
            VideoProfile = "advanced",
            FrameRate = 23.976,
            BitDepth = 8,
            ColorRange = "tv",
        },
    };

    private static string Row(IReadOnlyList<InfoSection> info, string section, string label) =>
        info.Single(s => s.Title == section).Rows.Single(r => r.Label == label).Value;

    [Fact]
    public void Transcode_shows_what_changed_and_why()
    {
        PlaybackPlan plan = Plan("server_transcode_hls", "copy_routes_exhausted",
            new EffectiveRecipeV3 { VideoCodec = "h264", AudioCodec = "aac", Width = 1920, Height = 1080, BitrateKbps = 8000 });
        var live = new EngineStats { VideoCodec = "h264", AudioCodec = "aac", VideoWidth = 1920, VideoHeight = 1080, HardwareDecoder = "d3d11va", AudioChannels = 2, AudioOutputFormat = "float" };

        IReadOnlyList<InfoSection> info = PlaybackInfo.Build(plan, null, live);

        Assert.Equal("Transcoding", Row(info, "Player", "Play method"));
        Assert.Equal("This file can't be streamed as is", Row(info, "Player", "Why"));
        Assert.Equal("HLS", Row(info, "Player", "Stream type"));
        Assert.Equal("HTTPS", Row(info, "Player", "Protocol"));
        Assert.Equal("H.264 (transcoded)", Row(info, "Playback stream", "Video codec"));
        Assert.Equal("AAC (transcoded)", Row(info, "Playback stream", "Audio codec"));
        Assert.Equal("8.0 Mbps", Row(info, "Playback stream", "Stream bitrate"));
        Assert.Equal("VC-1 Advanced", Row(info, "Source file", "Video codec"));
        Assert.Equal("TrueHD 5.1", Row(info, "Source file", "Audio codec"));
        Assert.Equal("18.0 Mbps", Row(info, "Source file", "Bitrate"));
        Assert.Equal("23.976 fps", Row(info, "Source file", "Frame rate"));
        Assert.Equal("SDR", Row(info, "Source file", "Video range"));
        Assert.Equal("Limited (TV)", Row(info, "Source file", "Colour range"));
        Assert.Equal("Hardware (d3d11va)", Row(info, "Video", "Decoder"));
    }

    [Fact]
    public void Direct_play_does_not_claim_a_transcode_and_shows_passthrough()
    {
        var live = new EngineStats
        {
            VideoCodec = "vc1", AudioCodec = "truehd", AudioOutputFormat = "spdif-truehd", AudioDevice = "WASAPI",
            SourceFps = 23.976, DisplayFps = 23.976, DroppedFrames = 2, DecoderDroppedFrames = 1,
            OutputPrimaries = "bt.709", OutputTransfer = "bt.1886", AudioSampleRate = 48000,
        };

        IReadOnlyList<InfoSection> info = PlaybackInfo.Build(Plan("original_http", "validated_original_playback"), null, live);

        Assert.Equal("Direct play", Row(info, "Player", "Play method"));
        Assert.Equal("VC-1", Row(info, "Playback stream", "Video codec"));
        Assert.Equal("TrueHD", Row(info, "Playback stream", "Audio codec"));
        Assert.Equal("Passthrough (TRUEHD) via WASAPI", Row(info, "Playback stream", "Audio output"));
        Assert.Equal("23.976 fps on a 23.976 Hz display", Row(info, "Video", "Frame rate"));
        Assert.Equal("SDR, BT.709", Row(info, "Video", "Output"));
        Assert.Equal("3", Row(info, "Video", "Dropped frames"));
        Assert.Equal("48,000 Hz", Row(info, "Source file", "Audio sample rate"));
        Assert.DoesNotContain(info.Single(s => s.Title == "Playback stream").Rows, r => r.Label == "Stream bitrate");
    }

    [Fact]
    public void Hdr_output_and_dolby_vision_source_are_named()
    {
        PlaybackPlan plan = Plan("original_http", "client_managed_dynamic_range") with
        {
            Source = new PlaybackSource("f1", 7200, "mkv", "hevc", 3840, 2160, "dolby_vision", "eac3", 6, "5.1", 60000)
            {
                DolbyVisionProfile = 8,
                Hdr10Plus = true,
                BitDepth = 10,
            },
        };
        var live = new EngineStats { OutputPrimaries = "bt.2020", OutputTransfer = "pq" };

        IReadOnlyList<InfoSection> info = PlaybackInfo.Build(plan, null, live);

        Assert.Equal("Dolby Vision (profile 8), HDR10+", Row(info, "Source file", "Video range"));
        Assert.Equal("HDR (PQ), BT.2020", Row(info, "Video", "Output"));
        Assert.Equal("10-bit", Row(info, "Source file", "Bit depth"));
        Assert.Equal("Original file; Veyra handles HDR", Row(info, "Player", "Why"));
    }

    [Fact]
    public void Unknown_reason_codes_are_tidied_not_hidden() =>
        Assert.Equal("Some new reason", PlaybackInfo.Reason("some_new_reason"));

    [Fact]
    public void Nothing_known_gives_an_empty_panel_not_a_crash() =>
        Assert.Equal(["Player"], PlaybackInfo.Build(null, null, null).Select(s => s.Title));

    [Fact]
    public void Skip_markers_are_listed_or_reported_missing()
    {
        var with = new WatchFileVersion
        {
            FileId = "f1",
            MarkerSegments = [new MarkerOccurrence("intro", 30, 90, null), new MarkerOccurrence("credits", 2500, 2600, null)],
        };
        Assert.Equal("Intro, credits", Row(PlaybackInfo.Build(null, with, null), "Source file", "Skip markers"));
        Assert.Equal("None found by the server", Row(PlaybackInfo.Build(null, new WatchFileVersion { FileId = "f2" }, null), "Source file", "Skip markers"));
    }
}
