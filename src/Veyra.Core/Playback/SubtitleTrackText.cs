namespace Veyra.Core.Playback;

/// <summary>Human-friendly text about subtitle tracks for menus.</summary>
public static class SubtitleTrackText
{
    /// <summary>A short format name for a subtitle codec ("hdmv_pgs_subtitle" becomes "PGS").</summary>
    public static string? FormatName(string? codec)
    {
        if (string.IsNullOrWhiteSpace(codec))
        {
            return null;
        }

        return codec.Trim().ToLowerInvariant() switch
        {
            "hdmv_pgs_subtitle" or "pgs" or "pgssub" or "sup" => "PGS",
            "dvd_subtitle" or "dvdsub" or "vobsub" => "VobSub",
            "dvb_subtitle" or "dvbsub" => "DVB",
            "dvb_teletext" => "Teletext",
            "subrip" or "srt" => "SRT",
            "ass" => "ASS",
            "ssa" => "SSA",
            "webvtt" or "vtt" => "WebVTT",
            "mov_text" or "tx3g" => "MP4 text",
            "eia_608" or "eia608" or "cea_608" or "cea608" => "CC",
            "ttml" => "TTML",
            string other => other.ToUpperInvariant(),
        };
    }

    /// <summary>Whether a track's label marks it as a commentary track.</summary>
    public static bool IsCommentary(string? label) =>
        label is not null && label.Contains("commentary", StringComparison.OrdinalIgnoreCase);
}
