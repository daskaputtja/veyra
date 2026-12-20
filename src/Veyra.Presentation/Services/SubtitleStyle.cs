using System.Globalization;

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
