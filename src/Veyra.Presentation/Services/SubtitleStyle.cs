using System.Globalization;
using Veyra.Core.Playback;

namespace Veyra.Presentation.Services;

/// <summary>How subtitles look. Applied to mpv live; stored per device.</summary>
public sealed record SubtitleStyle
{
    public static readonly IReadOnlyList<(int Percent, string Label)> Sizes =
        [(70, "Small"), (85, "Medium"), (100, "Normal"), (125, "Large"), (150, "Extra large"), (200, "Huge")];

    public static readonly IReadOnlyList<(string Color, string Label)> Colors =
    [
        ("#FFEDEDED", "White"), ("#FFFFE45C", "Yellow"), ("#FF7FE6FF", "Cyan"), ("#FF8CF08C", "Green"),
        ("#FFFF9ED2", "Pink"), ("#FFBDBDBD", "Grey"),
    ];

    public static readonly IReadOnlyList<(string Value, string Label)> Backgrounds =
        [("outline", "Outline"), ("shadow", "Drop shadow"), ("box", "Dark box"), ("none", "None")];

    public static readonly IReadOnlyList<string> Fonts =
        ["Segoe UI Variable Display", "Segoe UI", "Arial", "Verdana", "Tahoma", "Calibri", "Georgia", "Consolas"];

    public int SizePercent { get; init; } = 100;

    public string Color { get; init; } = "#FFEDEDED";

    public string Background { get; init; } = "outline";

    public string Font { get; init; } = "Segoe UI Variable Display";

    public bool Bold { get; init; } = true;

    /// <summary>How far to raise subtitles from the bottom, 0-30 (% of the screen).</summary>
    public int Raise { get; init; }

    /// <summary>Also restyle subtitles that carry their own styling (ASS/SSA, e.g. anime).</summary>
    public bool OverrideStyled { get; init; }

    /// <summary>mpv properties for this style. Each can be set at start-up or live.</summary>
    public IReadOnlyList<KeyValuePair<string, string>> ToMpvProperties()
    {
        string I(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);
        var props = new List<KeyValuePair<string, string>>
        {
            new("sub-font", Font),
            new("sub-bold", Bold ? "yes" : "no"),
            new("sub-font-size", "44"),
            new("sub-scale", I(Math.Clamp(SizePercent, 50, 250) / 100.0)),
            new("sub-color", Color),
            new("sub-pos", I(100 - Math.Clamp(Raise, 0, 30))),
            new("sub-ass-override", OverrideStyled ? "force" : "scale"),
        };

        switch (Background)
        {
            case "box":
                props.Add(new("sub-border-style", "background-box"));
                props.Add(new("sub-back-color", "#B3000000"));
                props.Add(new("sub-border-size", "0"));
                props.Add(new("sub-shadow-offset", "0"));
                break;
            case "shadow":
                props.Add(new("sub-border-style", "outline-and-shadow"));
                props.Add(new("sub-border-size", "0"));
                props.Add(new("sub-shadow-offset", "2.5"));
                props.Add(new("sub-shadow-color", "#CC000000"));
                break;
            case "none":
                props.Add(new("sub-border-style", "outline-and-shadow"));
                props.Add(new("sub-border-size", "0"));
                props.Add(new("sub-shadow-offset", "0"));
                break;
            default:
                props.Add(new("sub-border-style", "outline-and-shadow"));
                props.Add(new("sub-border-color", "#FF000000"));
                props.Add(new("sub-border-size", "2.5"));
                props.Add(new("sub-shadow-offset", "1"));
                props.Add(new("sub-shadow-color", "#80000000"));
                break;
        }

        return props;
    }
}

/// <summary>
/// Which subtitle style options can change the subtitles that are playing. Picture-based
/// subtitles (PGS, VobSub, DVB) are drawn as images, so mpv can scale and move them but not
/// recolour them; subtitles burned in by the server can't be changed at all.
/// </summary>
public sealed record SubtitleStyleSupport(bool Size, bool Look, string? Note)
{
    public static readonly SubtitleStyleSupport All = new(true, true, null);

    /// <param name="mode">The plan's subtitle mode (<c>off</c>, <c>burn_in</c>, ...).</param>
    /// <param name="track">The playing track, or null when subtitles are off.</param>
    /// <param name="overrideStyled">Whether "Apply to styled subtitles" is on.</param>
    public static SubtitleStyleSupport For(string? mode, SubtitleInventoryItemV3? track, bool overrideStyled)
    {
        if (mode == "off" || track is null)
        {
            return All;
        }

        if (mode == "burn_in" || track.Delivery == "burn_in_only")
        {
            return new(false, false, "Burned into the video by the server, so they can't be restyled");
        }

        string? format = SubtitleTrackText.FormatName(track.Codec);
        if (SubtitleResolver.IsBitmapCodec(track.Codec))
        {
            return new(true, false, $"{format} subtitles are images, so colour and background are fixed");
        }

        if (!overrideStyled && track.Codec?.ToLowerInvariant() is "ass" or "ssa")
        {
            return new(true, false, "Styled subtitles keep their look (Settings: Apply to styled subtitles)");
        }

        return All;
    }
}
