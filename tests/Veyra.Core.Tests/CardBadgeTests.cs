using Veyra.Core.Models;
using Veyra.Presentation.ViewModels;
using Xunit;

namespace Veyra.Core.Tests;

public sealed class CardBadgeTests
{
    [Theory]
    [InlineData("2160p", "DV", "atmos", "5.1", true, true, "4K DV|ATMOS|5.1", "MULTI-AUDIO|CC")]
    [InlineData("1080p", null, "eac3", "Stereo", false, false, "1080P|EAC3|STEREO", "")]
    [InlineData("2160p", "HDR10+", null, null, false, true, "4K HDR10+", "CC")]
    [InlineData("720p", "sdr", null, "7.1", false, false, "720P|7.1", "")]
    [InlineData(null, null, null, null, null, null, "", "")]
    public void BuildsSiloStyleBadges(string? res, string? hdr, string? audio, string? channels, bool? multiAudio, bool? multiSub, string quality, string features)
    {
        var overlay = new CatalogItemOverlay(res, hdr, audio, channels, null, null, null, multiAudio, multiSub);
        (IReadOnlyList<string> q, IReadOnlyList<string> f) = MediaCard.Badges(overlay);
        Assert.Equal(quality, string.Join("|", q));
        Assert.Equal(features, string.Join("|", f));
    }
}
