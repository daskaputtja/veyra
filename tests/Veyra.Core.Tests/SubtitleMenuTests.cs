using Veyra.Core.Playback;
using Veyra.Presentation.Services;
using Xunit;

namespace Veyra.Core.Tests;

public class SubtitleMenuTests
{
    private static SubtitleInventoryItemV3 Track(string codec, string? label = null, string delivery = "native") =>
        new("t1", 0, "embedded", codec, "eng", label, false, false, false, delivery, null, null, null, 3, null, true);

    [Theory]
    [InlineData("hdmv_pgs_subtitle", "PGS")]
    [InlineData("HDMV_PGS_SUBTITLE", "PGS")]
    [InlineData("dvd_subtitle", "VobSub")]
    [InlineData("subrip", "SRT")]
    [InlineData("webvtt", "WebVTT")]
    [InlineData("ass", "ASS")]
    [InlineData("mov_text", "MP4 text")]
    [InlineData("something_new", "SOMETHING_NEW")]
    public void Codec_names_are_friendly(string codec, string expected) =>
        Assert.Equal(expected, SubtitleTrackText.FormatName(codec));

    [Fact]
    public void Missing_codec_has_no_name() => Assert.Null(SubtitleTrackText.FormatName(" "));

    [Theory]
    [InlineData("English (Commentary #1)", true)]
    [InlineData("Director's commentary", true)]
    [InlineData("English (SDH)", false)]
    [InlineData(null, false)]
    public void Commentary_is_recognised(string? label, bool expected) =>
        Assert.Equal(expected, SubtitleTrackText.IsCommentary(label));

    [Fact]
    public void Pgs_keeps_size_but_not_colour_or_background()
    {
        SubtitleStyleSupport s = SubtitleStyleSupport.For("native", Track("hdmv_pgs_subtitle"), overrideStyled: false);
        Assert.True(s.Size);
        Assert.False(s.Look);
        Assert.Contains("PGS", s.Note);
    }

    [Fact]
    public void Text_subtitles_take_every_option() =>
        Assert.Equal(SubtitleStyleSupport.All, SubtitleStyleSupport.For("native", Track("subrip"), overrideStyled: false));

    [Fact]
    public void Subtitles_off_leaves_every_option_open() =>
        Assert.Equal(SubtitleStyleSupport.All, SubtitleStyleSupport.For("off", null, overrideStyled: false));

    [Fact]
    public void Burned_in_subtitles_take_no_style()
    {
        SubtitleStyleSupport s = SubtitleStyleSupport.For("burn_in", Track("hdmv_pgs_subtitle"), overrideStyled: false);
        Assert.False(s.Size);
        Assert.False(s.Look);
    }

    [Fact]
    public void Styled_ass_is_recoloured_only_when_override_is_on()
    {
        Assert.False(SubtitleStyleSupport.For("native", Track("ass"), overrideStyled: false).Look);
        Assert.True(SubtitleStyleSupport.For("native", Track("ass"), overrideStyled: true).Look);
    }
}
