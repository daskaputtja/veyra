using Veyra.Core.WatchParty;
using Xunit;

namespace Veyra.Core.Tests;

public sealed class WatchPartyMathTests
{
    private static readonly DateTimeOffset T = DateTimeOffset.Parse("2026-12-20T12:00:00Z", System.Globalization.CultureInfo.InvariantCulture);

    [Fact]
    public void ClockUsesLowestRoundTripSample()
    {
        var clock = new RoomClock(new FixedTime(T));
        Assert.Null(clock.Offset);
        // Server is 2 s ahead. Sample A: 200 ms rtt, slightly skewed. Sample B: 20 ms rtt, accurate.
        clock.AddSample(T, T.AddMilliseconds(2150), T.AddMilliseconds(2150), T.AddMilliseconds(200));
        clock.AddSample(T, T.AddMilliseconds(2010), T.AddMilliseconds(2010), T.AddMilliseconds(20));
        Assert.Equal(2000, clock.Offset!.Value.TotalMilliseconds, 1);
        Assert.Equal(T.AddMilliseconds(2000), clock.ServerNow);
    }

    [Fact]
    public void ClockRejectsBadSamplesAndRestartsOnSteps()
    {
        var clock = new RoomClock(new FixedTime(T));
        Assert.False(clock.AddSample(T, T.AddSeconds(1), T.AddSeconds(0.5), T.AddSeconds(1))); // negative hold
        Assert.False(clock.AddSample(T, T, T, T.AddSeconds(6))); // rtt > 5 s
        clock.AddSample(T, T.AddMilliseconds(1010), T.AddMilliseconds(1010), T.AddMilliseconds(20));
        Assert.Equal(1, clock.SampleCount);
        clock.AddSample(T, T.AddMilliseconds(9010), T.AddMilliseconds(9010), T.AddMilliseconds(20)); // clock stepped by 8 s
        Assert.Equal(1, clock.SampleCount);
        Assert.Equal(9000, clock.Offset!.Value.TotalMilliseconds, 1);
    }

    [Theory]
    [InlineData("seek", true, true, false, 100, 10, false, CatchupKind.Seek)]
    [InlineData("play", true, true, false, 100, 99.8, false, CatchupKind.None)]   // within deadband
    [InlineData("play", true, true, false, 100, 99, false, CatchupKind.Rate)]     // small gap, not buffered: nudge
    [InlineData("play", true, true, false, 100, 98.5, true, CatchupKind.Seek)]   // >1 s and buffered: seek
    [InlineData("play", true, true, false, 100, 93, false, CatchupKind.Seek)]     // >5 s: seek
    [InlineData("play", true, true, true, 100, 97.5, false, CatchupKind.Seek)]   // host seeks beyond 2 s
    [InlineData("pause", false, false, false, 100, 99.5, true, CatchupKind.None)]
    [InlineData("pause", false, false, false, 100, 98, true, CatchupKind.Seek)]
    public void CommandDecisions(string action, bool roomPlays, bool advancing, bool host, double target, double local, bool buffered, CatchupKind expected) =>
        Assert.Equal(expected, RoomCatchup.ForCommand(action, roomPlays, advancing, host, target, local, buffered).Kind);

    [Fact]
    public void LoopNudgesWithHysteresisAndQuantisedRates()
    {
        Assert.Equal(CatchupKind.None, RoomCatchup.ForLoop(0.3, nudging: false).Kind);
        Assert.Equal(CatchupKind.Rate, RoomCatchup.ForLoop(0.3, nudging: true).Kind);  // keep nudging until 0.1
        Assert.Equal(CatchupKind.None, RoomCatchup.ForLoop(0.05, nudging: true).Kind);
        Assert.Equal(1.01, RoomCatchup.RateFor(0.2));    // min 1%
        Assert.Equal(1.02, RoomCatchup.RateFor(0.5));    // 0.5/25 = 2%
        Assert.Equal(1.04, RoomCatchup.RateFor(3));      // max 4%
        Assert.Equal(0.985, RoomCatchup.RateFor(-0.4)); // ahead: slow down 1.6% → 1.5%
        Assert.Equal(CatchupKind.Seek, RoomCatchup.ForLoop(6, nudging: false).Kind);
    }

    [Fact]
    public void CommandProjectsRoomPosition()
    {
        var cmd = new TransportCommand { CommandId = "c", Action = "play", PositionSeconds = 100, ExecuteAt = T, PlaybackState = "playing" };
        Assert.Equal(110, cmd.PositionAt(T.AddSeconds(10)), 3);
        Assert.Equal(100, cmd.PositionAt(T.AddSeconds(-3)), 3);
        Assert.Equal(100, (cmd with { Action = "pause" }).PositionAt(T.AddSeconds(10)), 3);
        Assert.Equal(100, (cmd with { PlaybackState = "waiting" }).PositionAt(T.AddSeconds(10)), 3);
    }

    [Theory]
    [InlineData("abcd-2345", "ABCD2345")]
    [InlineData(" k7mp q2rs ", "K7MPQ2RS")]
    [InlineData("ABCD234", null)]
    [InlineData("ABCD2340", null)] // 0 is not in the alphabet
    public void NormalisesCodes(string input, string? expected) => Assert.Equal(expected, WatchPartyApi.NormalizeCode(input));

    [Theory]
    [InlineData("https://silo.example.com/rooms/join?token=TOKEN24CHARSXXXXXXXXXXXX", "TOKEN24CHARSXXXXXXXXXXXX")]
    [InlineData("silo://watch-party?server=https%3A%2F%2Fsilo.example.com&token=ABC", "ABC")]
    [InlineData("https://silo.example.com/movies?token=ABC", null)]
    [InlineData("not a link", null)]
    public void ReadsInviteLinks(string input, string? expected) => Assert.Equal(expected, WatchPartyApi.JoinTokenFromLink(input));

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
