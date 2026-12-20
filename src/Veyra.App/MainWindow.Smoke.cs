using Veyra.App.Platform;
using Veyra.Core.Playback;
using Veyra.Presentation.Services;

namespace Veyra.App;

/// <summary>
/// The player close smoke test (<c>Veyra.exe --smoke-player</c>), run by CI on every build.
/// <para>
/// Every way the player has crashed Veyra so far was in closing it: the video surface destroying the
/// player window a second time (fixed in 0.2.5), and the player touching an already-closed main window
/// (fixed in 0.2.4). Both were native or late crashes that no unit test sees, so this drives the real
/// windows through those paths: open and close the player, replace one player with another, and close
/// the app with a player still open. No server is needed: the player opens, starts mpv and then reports
/// that nothing is connected, which is enough to build and tear down every window involved.
/// </para>
/// </summary>
public sealed partial class MainWindow
{
    internal const string SmokePlayerArgument = "--smoke-player";

    private static readonly TimeSpan SmokeStep = TimeSpan.FromSeconds(3);

    internal async Task RunPlayerSmokeTestAsync()
    {
        Diagnostics.Log("Smoke: opening the player");
        OpenPlayer(new PlayerRoute(new PlayRequest("veyra-smoke-test")));
        await Task.Delay(SmokeStep);

        Diagnostics.Log("Smoke: closing the player");
        _player?.Close();
        await Task.Delay(SmokeStep);

        Diagnostics.Log("Smoke: replacing one player with another");
        OpenPlayer(new PlayerRoute(new PlayRequest("veyra-smoke-test")));
        await Task.Delay(SmokeStep);
        OpenPlayer(new PlayerRoute(new PlayRequest("veyra-smoke-test")));
        await Task.Delay(SmokeStep);

        Diagnostics.Log("Smoke: closing the app with the player open");
        Close();
    }
}
