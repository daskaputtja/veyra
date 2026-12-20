using Veyra.Core.Auth;
using Veyra.Core.Http;
using Veyra.Core.Models;
using Veyra.Core.Playback;
using Veyra.Core.Servers;
using Veyra.Core.WatchParty;
using Xunit;
using Xunit.Abstractions;

namespace Veyra.Integration.Tests;

/// <summary>A real party on a real Silo server: host (one profile) and guest (another profile).</summary>
public sealed class WatchPartyLiveTests(ITestOutputHelper output)
{
    private static readonly string? Address = Environment.GetEnvironmentVariable("VEYRA_LIVE_SERVER");

    internal static async Task<(SiloClient Client, WatchPartyApi Api, PlaybackApi Playback)> SignInAsync(string profileName, string device)
    {
        var identity = new ClientIdentity(device, device, "0.2.0", "10.0.26100");
        using var connector = new ServerConnector(identity);
        ServerConnection connection = await connector.ConnectAsync(Address!);
        var client = new SiloClient(connection.BaseUri, identity);
        var auth = new AuthService(client);
        await auth.LoginAsync(Environment.GetEnvironmentVariable("VEYRA_LIVE_USER") ?? "admin", Environment.GetEnvironmentVariable("VEYRA_LIVE_PASSWORD") ?? string.Empty);
        Profile profile = (await auth.ListProfilesAsync()).Items.First(p => p.Name == profileName);
        auth.SelectProfile(profile);
        var playback = new PlaybackApi(client);
        return (client, new WatchPartyApi(client, playback), playback);
    }

    [Fact]
    public async Task HostAndGuestConnectSeeEachOtherAndSyncClocks()
    {
        if (Address is null) return;
        var (hostClient, hostApi, _) = await SignInAsync("Admin", "veyra-host-test");
        var (guestClient, guestApi, _) = await SignInAsync("Guest", "veyra-guest-test");
        using (hostClient)
        using (guestClient)
        {
            WatchPartyAvailability availability = await hostApi.GetAvailabilityAsync();
            output.WriteLine($"Availability: {availability.Available} {availability.Reason}");
            Assert.True(availability.Available);

            await using WatchPartySession host = await WatchPartySession.CreateAsync(hostApi);
            output.WriteLine($"Room {host.RoomId} code {host.Room.Code} invite {host.InviteLink}");
            Assert.Equal("host", host.Room.SelfRole);

            await using WatchPartySession guest = await WatchPartySession.JoinAsync(guestApi, host.Room.Code[..4] + " " + host.Room.Code[4..].ToLowerInvariant());
            Assert.Equal("guest", guest.Room.SelfRole);
            Assert.Equal(host.RoomId, guest.RoomId);

            await Until(() => host.Room.Members.Count(m => m.Connected) == 2 && guest.Room.Members.Count(m => m.Connected) == 2, "both members connected");
            output.WriteLine("Members: " + string.Join(", ", host.Room.Members.Select(m => $"{m.DisplayName}{(m.IsHost ? " (host)" : string.Empty)}")));
            await Until(() => host.Clock.SampleCount >= 2 && guest.Clock.SampleCount >= 2, "clock samples");
            output.WriteLine($"Clock offsets: host {host.Clock.Offset?.TotalMilliseconds:0.0} ms, guest {guest.Clock.Offset?.TotalMilliseconds:0.0} ms");
            Assert.InRange(host.Clock.Offset!.Value.TotalMilliseconds, -500, 500);

            PartyEndReason? guestEnd = null;
            guest.Ended += (_, r) => guestEnd = r;
            await host.EndAsync();
            await Until(() => guestEnd is not null, "guest told the party ended");
            Assert.Equal(PartyEndReason.Closed, guestEnd);
        }
    }

    internal static async Task Until(Func<bool> condition, string what, int seconds = 20)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException("Timed out waiting for " + what);
            }

            await Task.Delay(100);
        }
    }
}

/// <summary>Two real mpv players kept in sync by a real Silo room.</summary>
public sealed class WatchPartySyncTests(ITestOutputHelper output)
{
    private sealed class Member : IAsyncDisposable
    {
        public required SiloClient Client { get; init; }
        public required Veyra.Mpv.MpvPlayer Mpv { get; init; }
        public required Veyra.Presentation.Playback.MpvVideoEngine Engine { get; init; }
        public required PlaybackController Controller { get; init; }
        public RoomPlaybackBinding? Binding { get; set; }

        public async ValueTask DisposeAsync()
        {
            if (Binding is not null) await Binding.DisposeAsync();
            await Controller.DisposeAsync();
            Engine.Dispose();
            Mpv.Dispose();
            Client.Dispose();
        }
    }

    private static async Task<(Member Member, WatchPartyApi Api)> MemberAsync(string profile, string device)
    {
        var (client, api, playback) = await WatchPartyLiveTests.SignInAsync(profile, device);
        var mpv = Veyra.Mpv.MpvPlayer.Create(new Veyra.Mpv.MpvPlayerOptions { VideoOutput = "null", AudioOutput = "null", HardwareDecoding = "no", LogLevel = null });
        var engine = new Veyra.Presentation.Playback.MpvVideoEngine(mpv);
        var env = new DeviceEnvironment("0.2.0", null, "dev", "10.0.26100", "Test", device, null, "libmpv", [], false, "mon", "speaker", "ep");
        var controller = new PlaybackController(playback, engine, () => env, Path.Combine(Path.GetTempPath(), "veyra-party-" + device));
        return (new Member { Client = client, Mpv = mpv, Engine = engine, Controller = controller }, api);
    }

    [Fact]
    public async Task TwoPlayersPlayPauseAndSeekTogether()
    {
        if (Environment.GetEnvironmentVariable("VEYRA_LIVE_SERVER") is null) return;
        var (h, hostApi) = await MemberAsync("Admin", "veyra-sync-host");
        var (g, guestApi) = await MemberAsync("Guest", "veyra-sync-guest");
        await using (h)
        await using (g)
        {
            await using WatchPartySession host = await WatchPartySession.CreateAsync(hostApi);
            await using WatchPartySession guest = await WatchPartySession.JoinAsync(guestApi, host.Room.Code);
            await WatchPartyLiveTests.Until(() => host.Room.Members.Count(m => m.Connected) == 2, "both connected");
            // Silo remembers the host's last policy for new rooms; start from Host only.
            await host.SetEveryoneCanControlAsync(false);
            await WatchPartyLiveTests.Until(() => !guest.Room.GuestsCanSeek && guest.Room.GuestControlPolicy == "host_only", "host-only policy");

            var catalog = new Veyra.Core.Catalog.CatalogService(h.Client);
            CatalogItem movie = (await catalog.SearchAsync("Second Feature")).Items.First(i => i.Title == "Second Feature");
            await host.StageAsync(movie.ContentId, null, null);
            await host.StartPlaybackAsync();
            await WatchPartyLiveTests.Until(() => guest.Room.IsPlaying, "guest sees playing");
            output.WriteLine($"Room playing: revision {host.Room.SelectionRevision}, file {host.Room.SelectedFileId}, state {host.Room.PlaybackState}");

            h.Binding = new RoomPlaybackBinding(host, h.Controller, h.Engine);
            g.Binding = new RoomPlaybackBinding(guest, g.Controller, g.Engine);
            await Task.WhenAll(h.Binding.StartAsync(), g.Binding.StartAsync());

            await WatchPartyLiveTests.Until(() => h.Binding.IsAttached && g.Binding.IsAttached, "both sessions attached");
            await WatchPartyLiveTests.Until(() => host.Room.PlaybackState == "playing" && !h.Engine.IsPaused && !g.Engine.IsPaused, "room plays after readiness", 30);
            await Task.Delay(3000);
            double gap = Math.Abs(h.Controller.SourcePosition - g.Controller.SourcePosition);
            output.WriteLine($"Playing: host {h.Controller.SourcePosition:0.00}s guest {g.Controller.SourcePosition:0.00}s gap {gap:0.000}s");
            Assert.InRange(gap, 0, 0.6);

            // Guest can't control a host-only room.
            await g.Binding.RequestPlayPauseAsync();
            await Task.Delay(2500);
            Assert.False(h.Engine.IsPaused);

            // Host pauses: both pause near the same frame.
            await h.Binding.RequestPlayPauseAsync();
            await WatchPartyLiveTests.Until(() => h.Engine.IsPaused && g.Engine.IsPaused, "both paused");
            await Task.Delay(800);
            output.WriteLine($"Paused: host {h.Controller.SourcePosition:0.00}s guest {g.Controller.SourcePosition:0.00}s");
            Assert.InRange(Math.Abs(h.Controller.SourcePosition - g.Controller.SourcePosition), 0, 0.6);

            // Host jumps to 40 s: both land there.
            await h.Binding.RequestSeekAsync(40);
            await WatchPartyLiveTests.Until(() => Math.Abs(h.Controller.SourcePosition - 40) < 1 && Math.Abs(g.Controller.SourcePosition - 40) < 1, "both at 40s");
            output.WriteLine($"Seeked: host {h.Controller.SourcePosition:0.00}s guest {g.Controller.SourcePosition:0.00}s");

            // Everyone may control: now the guest resumes for both.
            await host.SetEveryoneCanControlAsync(true);
            await WatchPartyLiveTests.Until(() => guest.Room.SelfCanControlTransport, "guest allowed");
            await g.Binding.RequestPlayPauseAsync();
            await WatchPartyLiveTests.Until(() => !h.Engine.IsPaused && !g.Engine.IsPaused, "guest resumed for everyone");
            await Task.Delay(4000);
            gap = Math.Abs(h.Controller.SourcePosition - g.Controller.SourcePosition);
            output.WriteLine($"Resumed by guest: host {h.Controller.SourcePosition:0.00}s guest {g.Controller.SourcePosition:0.00}s gap {gap:0.000}s");
            Assert.InRange(gap, 0, 0.6);

            await host.EndAsync();
        }
    }
}
