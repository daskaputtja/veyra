using Veyra.Mpv;
using Veyra.Presentation.Playback;
using Veyra.Presentation.Services;
using Xunit;
using Xunit.Abstractions;

namespace Veyra.Integration.Tests;

/// <summary>Every subtitle style option must map to properties a real libmpv accepts.</summary>
public sealed class SubtitleStyleTests(ITestOutputHelper output)
{
    [Fact]
    public void EveryStyleAppliesToLibmpv()
    {
        MpvPlayer player;
        try
        {
            player = MpvPlayer.Create(new MpvPlayerOptions { VideoOutput = "null", AudioOutput = "null", HardwareDecoding = "no", LogLevel = null });
        }
        catch (DllNotFoundException)
        {
            return;
        }

        using (player)
        using (var engine = new MpvVideoEngine(player))
        {
            output.WriteLine("mpv " + player.GetString("mpv-version"));
            foreach ((string background, _) in SubtitleStyle.Backgrounds)
            {
                foreach ((int size, _) in SubtitleStyle.Sizes)
                {
                    var style = new SubtitleStyle { Background = background, SizePercent = size, Color = "#FFFFE45C", Raise = 10, OverrideStyled = true };
                    IReadOnlyList<string> skipped = engine.Apply(style.ToMpvProperties());
                    // sub-border-style arrived in mpv 0.38; older builds (Ubuntu's 0.37) lack it. Windows builds are current.
                    Assert.All(skipped, s => Assert.Equal("sub-border-style", s));
                    Assert.Equal(size / 100.0, player.GetDouble("sub-scale")!.Value, 3);
                }
            }

            Assert.Equal(90, player.GetDouble("sub-pos")!.Value, 3);
            Assert.Equal("force", player.GetString("sub-ass-override"));
            Assert.Contains("FFE45C", player.GetString("sub-color") ?? string.Empty, StringComparison.OrdinalIgnoreCase);

            engine.SubtitleOffset = 0.3;
            Assert.Equal(0.3, player.GetDouble("sub-delay")!.Value, 3);
            engine.AudioOffset = -0.2;
            Assert.Equal(-0.2, engine.AudioOffset, 3);
        }
    }
}
