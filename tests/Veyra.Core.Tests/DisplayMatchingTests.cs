using Veyra.Core.Playback;
using Veyra.Presentation.Playback;
using Veyra.Presentation.Services;
using Xunit;

namespace Veyra.Core.Tests;

public sealed class DisplayMatchingTests
{
    private static readonly DisplayMode Desktop60 = new(3840, 2160, 60);

    /// <summary>A typical 4K TV: NTSC and integer rates, plus a lower resolution that must never be chosen.</summary>
    private static readonly DisplayMode[] TvModes =
    [
        new(3840, 2160, 60), new(3840, 2160, 60 / 1.001), new(3840, 2160, 50), new(3840, 2160, 30), new(3840, 2160, 30 / 1.001),
        new(3840, 2160, 25), new(3840, 2160, 24), new(3840, 2160, 24 / 1.001), new(3840, 2160, 120), new(3840, 2160, 120 / 1.001),
        new(1920, 1080, 24 / 1.001),
    ];

    [Theory]
    [InlineData(23, 23.976)]
    [InlineData(24, 24)]
    [InlineData(29, 29.97)]
    [InlineData(59, 59.94)]
    [InlineData(60, 60)]
    [InlineData(119, 119.88)]
    [InlineData(144, 144)]
    [InlineData(165, 165)]
    [InlineData(50, 50)]
    public void WindowsWholeNumberRatesMapToRealRates(int windows, double expected) =>
        Assert.Equal(expected, DisplayMode.FromWindowsFrequency(windows), 2);

    [Theory]
    [InlineData(23.976, 24 / 1.001)] // film on NTSC hardware
    [InlineData(23.98, 24 / 1.001)]  // servers that round
    [InlineData(24.0, 24)]
    [InlineData(25.0, 25)]
    [InlineData(29.97, 30 / 1.001)]
    [InlineData(50.0, 50)]
    public void ExactRatePicksTheVideosOwnRate(double fps, double expected)
    {
        DisplayMode? chosen = RefreshRateMatcher.Choose(RefreshRateMatching.ExactRate, fps, Desktop60 with { RefreshHz = 120 }, TvModes);

        Assert.NotNull(chosen);
        Assert.Equal(expected, chosen!.RefreshHz, 3);
        Assert.Equal(3840, chosen.Width);
    }

    [Fact]
    public void HighestMultiplePrefersTheFastestRateThatFits()
    {
        DisplayMode? chosen = RefreshRateMatcher.Choose(RefreshRateMatching.HighestMultiple, 23.976, Desktop60, TvModes);

        Assert.Equal(120 / 1.001, chosen!.RefreshHz, 3);
    }

    [Fact]
    public void ExactNtscRateBeatsTheNearbyWholeRate()
    {
        // TvModes offers both 24 and 23.976: film must land on 23.976.
        Assert.Equal(24 / 1.001, RefreshRateMatcher.Choose(RefreshRateMatching.ExactRate, 23.976, Desktop60, TvModes)!.RefreshHz, 3);
        Assert.Equal(120 / 1.001, RefreshRateMatcher.Choose(RefreshRateMatching.HighestMultiple, 23.976, Desktop60, TvModes)!.RefreshHz, 3);
    }

    /// <summary>A 180 Hz PC monitor: whole-number rates only, none an exact multiple of 23.976 (real report, 0.2.6).</summary>
    private static readonly DisplayMode[] Monitor180 =
    [
        new(3840, 2160, 60), new(3840, 2160, 60 / 1.001), new(3840, 2160, 120), new(3840, 2160, 144),
        new(3840, 2160, 165), new(3840, 2160, 180),
    ];

    [Fact]
    public void MonitorWithoutNtscRatesFallsBackToANearMultipleInsteadOfStayingAt180()
    {
        var at180 = new DisplayMode(3840, 2160, 180);

        Assert.Equal(144, RefreshRateMatcher.Choose(RefreshRateMatching.HighestMultiple, 23.976, at180, Monitor180)!.RefreshHz);
        Assert.Equal(120, RefreshRateMatcher.Choose(RefreshRateMatching.ExactRate, 23.976, at180, Monitor180)!.RefreshHz);
    }

    [Fact]
    public void ANearMultipleAlreadyInUseIsLeftAloneWhenNothingExactExists()
    {
        Assert.Null(RefreshRateMatcher.Choose(RefreshRateMatching.HighestMultiple, 23.976, new DisplayMode(3840, 2160, 144), Monitor180));
        Assert.Null(RefreshRateMatcher.Choose(RefreshRateMatching.ExactRate, 23.976, new DisplayMode(3840, 2160, 120), Monitor180));
    }

    [Fact]
    public void NothingNearEnoughStillChangesNothing()
    {
        DisplayMode[] odd = [new(3840, 2160, 165), new(3840, 2160, 180)];

        Assert.Null(RefreshRateMatcher.Choose(RefreshRateMatching.HighestMultiple, 23.976, new DisplayMode(3840, 2160, 180), odd));
    }

    [Theory]
    [InlineData(60.0)]
    [InlineData(30.0)]
    [InlineData(20.0)] // 60 is 3 × 20
    public void HighestMultipleLeavesAFittingRateAlone(double fps) =>
        Assert.Null(RefreshRateMatcher.Choose(RefreshRateMatching.HighestMultiple, fps, Desktop60, TvModes));

    [Fact]
    public void ExactRateLeavesTheDisplayAloneOnlyWhenItIsAlreadyAtTheVideosRate()
    {
        Assert.Null(RefreshRateMatcher.Choose(RefreshRateMatching.ExactRate, 60, Desktop60, TvModes));
        Assert.Equal(30, RefreshRateMatcher.Choose(RefreshRateMatching.ExactRate, 30, Desktop60, TvModes)!.RefreshHz);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0.0)]
    [InlineData(double.NaN)]
    [InlineData(1000.0)]
    public void UnknownOrSillyFrameRatesChangeNothing(double? fps) =>
        Assert.Null(RefreshRateMatcher.Choose(RefreshRateMatching.ExactRate, fps, Desktop60, TvModes));

    [Fact]
    public void OffChangesNothing() =>
        Assert.Null(RefreshRateMatcher.Choose(RefreshRateMatching.Off, 23.976, Desktop60, TvModes));

    [Fact]
    public void NeverChangesResolution()
    {
        DisplayMode[] modes = [new(3840, 2160, 60), new(1920, 1080, 24 / 1.001)];

        Assert.Null(RefreshRateMatcher.Choose(RefreshRateMatching.ExactRate, 23.976, Desktop60, modes));
    }

    [Theory]
    [InlineData("hdr10", true)]
    [InlineData("HDR10_PLUS", true)]
    [InlineData("hlg", true)]
    [InlineData("dolby_vision", true)]
    [InlineData("dovi", true)]
    [InlineData("sdr", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void RecognisesHdrRanges(string? range, bool hdr) => Assert.Equal(hdr, DynamicRanges.IsHdr(range));

    [Fact]
    public void PlanRangePrefersWhatTheServerActuallySends()
    {
        PlaybackPlan plan = Plan("hdr10", 23.976) with { EffectiveRecipe = new EffectiveRecipeV3 { DynamicRange = "sdr" } };

        Assert.Equal("sdr", DynamicRanges.OfPlan(plan));
        Assert.Equal("hdr10", DynamicRanges.OfPlan(plan with { EffectiveRecipe = null }));
    }

    // ---- DisplayMatcher ----

    [Fact]
    public async Task DoesNothingWhenBothSettingsAreOff()
    {
        var display = new FakeDisplay();
        DisplayMatcher matcher = Matcher(display, new LocalPreferences(), out List<TimeSpan> waits);

        await matcher.PrepareAsync(Plan("hdr10", 23.976));

        Assert.Equal(0, display.Queries);
        Assert.Empty(display.Calls);
        Assert.Empty(waits);
    }

    [Fact]
    public async Task HdrVideoTurnsHdrOnThenMatchesRateThenWaitsOnce()
    {
        var display = new FakeDisplay();
        DisplayMatcher matcher = Matcher(display, Both, out List<TimeSpan> waits);

        await matcher.PrepareAsync(Plan("hdr10", 23.976));

        Assert.Equal(["hdr on", "mode 3840x2160 @ 23.976 Hz"], display.Calls);
        Assert.Single(waits);
        Assert.True(matcher.HasChanges);
    }

    [Fact]
    public async Task RestorePutsBackOnlyWhatThePlayerChangedAndOnlyOnce()
    {
        var display = new FakeDisplay();
        DisplayMatcher matcher = Matcher(display, Both, out _);
        await matcher.PrepareAsync(Plan("hdr10", 23.976));
        display.Calls.Clear();

        matcher.Restore();
        matcher.Restore();

        Assert.Equal(["restore mode", "hdr off"], display.Calls);
        Assert.False(matcher.HasChanges);
    }

    [Fact]
    public async Task NeverTurnsOffHdrTheViewerTurnedOn()
    {
        var display = new FakeDisplay { HdrOn = true };
        DisplayMatcher matcher = Matcher(display, Both, out _);

        await matcher.PrepareAsync(Plan("sdr", 60));
        matcher.Restore();

        Assert.Empty(display.Calls);
    }

    [Fact]
    public async Task SdrEpisodeAfterHdrEpisodeTurnsPlayersHdrBackOff()
    {
        var display = new FakeDisplay();
        DisplayMatcher matcher = Matcher(display, Both with { RefreshRateMatching = nameof(RefreshRateMatching.Off) }, out List<TimeSpan> waits);

        await matcher.PrepareAsync(Plan("hdr10", 24));
        await matcher.PrepareAsync(Plan("sdr", 24));

        Assert.Equal(["hdr on", "hdr off"], display.Calls);
        Assert.Equal(2, waits.Count);
        Assert.False(matcher.HasChanges);
    }

    [Fact]
    public async Task SecondFileAtTheSameRateDoesNotSwitchOrWaitAgain()
    {
        var display = new FakeDisplay();
        DisplayMatcher matcher = Matcher(display, Both, out List<TimeSpan> waits);

        await matcher.PrepareAsync(Plan("sdr", 23.976));
        await matcher.PrepareAsync(Plan("sdr", 23.976));

        Assert.Single(display.Calls);
        Assert.Single(waits);
    }

    [Fact]
    public async Task HdrNotSupportedOrRefusedStillPlays()
    {
        var display = new FakeDisplay { HdrSupported = false };
        DisplayMatcher matcher = Matcher(display, Both with { RefreshRateMatching = nameof(RefreshRateMatching.Off) }, out List<TimeSpan> waits);
        await matcher.PrepareAsync(Plan("hdr10", 24));

        var refusing = new FakeDisplay { Refuse = true };
        DisplayMatcher other = Matcher(refusing, Both, out List<TimeSpan> otherWaits);
        await other.PrepareAsync(Plan("hdr10", 23.976));

        Assert.Empty(display.Calls);
        Assert.Empty(waits);
        Assert.Empty(otherWaits);
        Assert.False(other.HasChanges);
    }

    [Fact]
    public async Task AThrowingDisplayNeverStopsPlayback()
    {
        var display = new FakeDisplay { Throw = true };
        DisplayMatcher matcher = Matcher(display, Both, out _);

        await matcher.PrepareAsync(Plan("hdr10", 23.976));
        matcher.Restore();
    }

    [Fact]
    public async Task UnreadableDisplayIsLeftAlone()
    {
        var display = new FakeDisplay { Unreadable = true };
        DisplayMatcher matcher = Matcher(display, Both, out List<TimeSpan> waits);

        await matcher.PrepareAsync(Plan("hdr10", 23.976));

        Assert.Empty(display.Calls);
        Assert.Empty(waits);
    }

    private static readonly LocalPreferences Both = new()
    {
        HdrSwitching = nameof(HdrSwitching.Auto),
        RefreshRateMatching = nameof(RefreshRateMatching.ExactRate),
    };

    private static DisplayMatcher Matcher(FakeDisplay display, LocalPreferences prefs, out List<TimeSpan> waits)
    {
        var list = new List<TimeSpan>();
        waits = list;
        return new DisplayMatcher(display, () => prefs, _ => { }, (t, _) =>
        {
            list.Add(t);
            return Task.CompletedTask;
        });
    }

    private static PlaybackPlan Plan(string range, double fps) => new()
    {
        PlanId = "p",
        PlanAttemptKey = "k",
        Delivery = "original_http",
        Stream = new StreamV3("https://silo.example/stream/1?st=x", "https", "mkv", null, "none", null),
        Timeline = new TimelineV3(0, 0, 0, 0, null, null, true, "none"),
        Subtitle = new SubtitleDecisionV3("off", null, null, null, []),
        EffectiveMediaFileId = "f1",
        Source = new PlaybackSource("f1", 5400, "mkv", "hevc", 3840, 2160, range, "eac3", 6, "5.1", 40000) { FrameRate = fps },
    };

    private sealed class FakeDisplay : IDisplayControl
    {
        public List<string> Calls { get; } = [];

        public int Queries { get; private set; }

        public DisplayMode Current { get; set; } = Desktop60;

        public bool HdrSupported { get; set; } = true;

        public bool HdrOn { get; set; }

        public bool Refuse { get; set; }

        public bool Throw { get; set; }

        public bool Unreadable { get; set; }

        public DisplayStatus? Query()
        {
            Queries++;
            if (Throw)
            {
                throw new InvalidOperationException("driver said no");
            }

            return Unreadable ? null : new DisplayStatus(@"\\.\DISPLAY1", Current, TvModes, HdrSupported, HdrOn);
        }

        public bool SetMode(string deviceName, DisplayMode mode)
        {
            if (Refuse)
            {
                return false;
            }

            Calls.Add("mode " + mode);
            Current = mode;
            return true;
        }

        public bool RestoreMode(string deviceName)
        {
            Calls.Add("restore mode");
            Current = Desktop60;
            return true;
        }

        public bool SetHdr(string deviceName, bool enabled)
        {
            if (Refuse)
            {
                return false;
            }

            Calls.Add(enabled ? "hdr on" : "hdr off");
            HdrOn = enabled;
            return true;
        }
    }
}
