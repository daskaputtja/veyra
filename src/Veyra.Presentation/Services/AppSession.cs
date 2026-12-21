using Veyra.Core.Auth;
using Veyra.Core.Catalog;
using Veyra.Core.Http;
using Veyra.Core.Models;
using Veyra.Core.Playback;
using Veyra.Core.Servers;

namespace Veyra.Presentation.Services;

/// <summary>A server the user has connected to (non-secret part; tokens live in <see cref="ISecretStore"/>).</summary>
public sealed record SavedServer(string ServerId, string Name, string BaseUrl, string? Username, string? LastProfileId);

public sealed record SavedServers(IReadOnlyList<SavedServer> Servers, string? ActiveServerId);

/// <summary>
/// The signed-in state of the app: active server, account session and profile, plus the services
/// bound to them. Persists the server list and encrypted tokens so a restart resumes where it was.
/// </summary>
public sealed class AppSession : IDisposable
{
    private const string ServersFile = "servers";
    private readonly ISecretStore _secrets;
    private readonly ISettingsStore _settings;
    private SiloClient? _client;

    public AppSession(ClientIdentity identity, ISecretStore secrets, ISettingsStore settings)
    {
        Identity = identity ?? throw new ArgumentNullException(nameof(identity));
        _secrets = secrets ?? throw new ArgumentNullException(nameof(secrets));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        Preferences = _settings.Read<LocalPreferences>("preferences") ?? new LocalPreferences();
    }

    public ClientIdentity Identity { get; }

    public SavedServer? Server { get; private set; }

    public SiloClient Client => _client ?? throw new InvalidOperationException("No server is connected.");

    public AuthService Auth { get; private set; } = null!;

    public CatalogService Catalog { get; private set; } = null!;

    public PlaybackApi Playback { get; private set; } = null!;

    public PersonalService Personal { get; private set; } = null!;

    public Account? Account { get; private set; }

    public Profile? Profile { get; private set; }

    public IReadOnlyList<UserLibrary> Libraries { get; private set; } = [];

    public LocalPreferences Preferences { get; private set; }

    /// <summary>Live updates for the signed-in profile (Home refreshes itself from these).</summary>
    public LiveUpdates Live { get; } = new();

    public bool HasServer => _client is not null;

    /// <summary>Raised when the server ends the account session (refresh refused).</summary>
    public event EventHandler? SignedOut;

    /// <summary>Raised when the selected profile's PIN proof expires.</summary>
    public event EventHandler? ProfileLocked;

    public SavedServers LoadServers() => _settings.Read<SavedServers>(ServersFile) ?? new SavedServers([], null);

    /// <summary>Restores the last server and session. Returns true when an account session is ready.</summary>
    public async Task<bool> TryRestoreAsync(CancellationToken cancellationToken = default)
    {
        SavedServers saved = LoadServers();
        SavedServer? server = saved.Servers.FirstOrDefault(s => s.ServerId == saved.ActiveServerId) ?? (saved.Servers.Count > 0 ? saved.Servers[0] : null);
        if (server is null)
        {
            return false;
        }

        Bind(server);
        if (ReadTokens(server.ServerId) is not { } tokens)
        {
            return false;
        }

        Client.SetTokens(tokens);
        try
        {
            Account = await Auth.GetAccountAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (SiloApiException ex) when (ex.Status == System.Net.HttpStatusCode.Unauthorized)
        {
            Client.SetTokens(null);
            return false;
        }
    }

    /// <summary>Profile to enter automatically after restore: the last one used, when it has no PIN.</summary>
    public async Task<Profile?> TryRestoreProfileAsync(CancellationToken cancellationToken = default)
    {
        if (Server?.LastProfileId is not { } lastId)
        {
            return null;
        }

        ProfileCollection profiles = await Auth.ListProfilesAsync(cancellationToken).ConfigureAwait(false);
        Profile? profile = profiles.Items.FirstOrDefault(p => p.Id == lastId);
        if (profile is null)
        {
            return null;
        }

        if (profile.HasPin)
        {
            string? pinToken = _secrets.Read(ProfileTokenKey(Server.ServerId, profile.Id));
            if (string.IsNullOrEmpty(pinToken))
            {
                return null;
            }

            Client.Profile = new ProfileProof(profile.Id, pinToken);
        }
        else
        {
            Auth.SelectProfile(profile);
        }

        await EnterProfileAsync(profile, cancellationToken).ConfigureAwait(false);
        return profile;
    }

    /// <summary>Makes <paramref name="connection"/> the active server (signed out until sign-in).</summary>
    public void UseServer(ServerConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        SavedServers saved = LoadServers();
        SavedServer? existing = saved.Servers.FirstOrDefault(s => s.ServerId == connection.ServerId);
        var server = new SavedServer(connection.ServerId, connection.Name, connection.BaseUri.AbsoluteUri, existing?.Username, existing?.LastProfileId);
        SaveServer(server);
        Bind(server);
        if (ReadTokens(server.ServerId) is { } tokens)
        {
            Client.SetTokens(tokens);
        }
    }

    public async Task SignInAsync(string username, string password, CancellationToken cancellationToken = default)
    {
        Account = await Auth.LoginAsync(username, password, cancellationToken).ConfigureAwait(false);
        SaveServer(Server! with { Username = Account.Username });
    }

    /// <summary>Call after a device-code sign-in installed tokens.</summary>
    public async Task CompleteDeviceSignInAsync(CancellationToken cancellationToken = default)
    {
        Account = await Auth.GetAccountAsync(cancellationToken).ConfigureAwait(false);
        SaveServer(Server! with { Username = Account.Username });
    }

    /// <summary>Selects an unlocked profile, or verifies a PIN; returns false for a wrong PIN.</summary>
    public async Task<bool> SelectProfileAsync(Profile profile, string? pin, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profile);
        if (profile.HasPin)
        {
            if (string.IsNullOrEmpty(pin) || !await Auth.VerifyPinAndSelectAsync(profile, pin, cancellationToken).ConfigureAwait(false))
            {
                return false;
            }

            _secrets.Write(ProfileTokenKey(Server!.ServerId, profile.Id), Client.Profile?.ProfileToken);
        }
        else
        {
            Auth.SelectProfile(profile);
        }

        await EnterProfileAsync(profile, cancellationToken).ConfigureAwait(false);
        return true;
    }

    public async Task RefreshLibrariesAsync(CancellationToken cancellationToken = default) =>
        Libraries = await Catalog.GetLibrariesAsync(cancellationToken).ConfigureAwait(false);

    /// <summary>Leaves the profile but keeps the account signed in.</summary>
    public void LeaveProfile()
    {
        Live.Stop();
        Profile = null;
        Libraries = [];
        if (_client is not null)
        {
            _client.Profile = null;
        }
    }

    public async Task SignOutAsync(CancellationToken cancellationToken = default)
    {
        if (_client is not null)
        {
            await Auth.LogoutAsync(cancellationToken).ConfigureAwait(false);
        }

        Account = null;
        LeaveProfile();
    }

    /// <summary>Forgets the active server entirely (for "Change server").</summary>
    public void ForgetActiveServer()
    {
        if (Server is null)
        {
            return;
        }

        SavedServers saved = LoadServers();
        _settings.Write(ServersFile, new SavedServers(saved.Servers.Where(s => s.ServerId != Server.ServerId).ToList(), null));
        _secrets.Write(TokenKey(Server.ServerId), null);
        Unbind();
    }

    public void SavePreferences(LocalPreferences preferences)
    {
        Preferences = preferences ?? throw new ArgumentNullException(nameof(preferences));
        _settings.Write("preferences", preferences);
    }

    /// <summary>The URI an image field resolves to, or null.</summary>
    public Uri? Image(string? url) => _client?.ResolveUrl(url);

    public void Dispose()
    {
        Unbind();
        Live.Dispose();
    }

    private async Task EnterProfileAsync(Profile profile, CancellationToken cancellationToken)
    {
        Profile = profile;
        SaveServer(Server! with { LastProfileId = profile.Id });
        await RefreshLibrariesAsync(cancellationToken).ConfigureAwait(false);

        // The socket ticket is minted with the profile proof selected above, so events are this profile's.
        Live.Start(Client);
    }

    private void Bind(SavedServer server)
    {
        Unbind();
        Server = server;
        _client = new SiloClient(new Uri(server.BaseUrl), Identity);
        _client.TokensChanged += OnTokensChanged;
        _client.SessionEnded += OnSessionEnded;
        _client.ProfileProofRejected += OnProfileProofRejected;
        Auth = new AuthService(_client);
        Catalog = new CatalogService(_client);
        Playback = new PlaybackApi(_client);
        Personal = new PersonalService(_client, () => Catalog.Widths);
    }

    private void Unbind()
    {
        Live.Stop();
        if (_client is null)
        {
            return;
        }

        _client.TokensChanged -= OnTokensChanged;
        _client.SessionEnded -= OnSessionEnded;
        _client.ProfileProofRejected -= OnProfileProofRejected;
        _client.Dispose();
        _client = null;
        Server = null;
        Account = null;
        Profile = null;
    }

    private void OnTokensChanged(object? sender, SessionTokens? tokens)
    {
        if (Server is { } server)
        {
            _secrets.Write(TokenKey(server.ServerId), tokens is null
                ? null
                : string.Join('\n', tokens.AccessToken, tokens.RefreshToken, tokens.ExpiresAt.ToUnixTimeSeconds(), (long)tokens.Lifetime.TotalSeconds));
        }
    }

    private void OnSessionEnded(object? sender, EventArgs e)
    {
        Live.Stop();
        Account = null;
        Profile = null;
        SignedOut?.Invoke(this, EventArgs.Empty);
    }

    private void OnProfileProofRejected(object? sender, EventArgs e)
    {
        Live.Stop();
        if (Server is { } server && Profile is { } profile)
        {
            _secrets.Write(ProfileTokenKey(server.ServerId, profile.Id), null);
        }

        ProfileLocked?.Invoke(this, EventArgs.Empty);
    }

    private SessionTokens? ReadTokens(string serverId)
    {
        string? raw = _secrets.Read(TokenKey(serverId));
        string[]? parts = raw?.Split('\n');
        if (parts is not { Length: 4 } ||
            !long.TryParse(parts[2], System.Globalization.CultureInfo.InvariantCulture, out long expires) ||
            !long.TryParse(parts[3], System.Globalization.CultureInfo.InvariantCulture, out long lifetime))
        {
            return null;
        }

        return new SessionTokens(parts[0], parts[1], DateTimeOffset.FromUnixTimeSeconds(expires), TimeSpan.FromSeconds(lifetime));
    }

    private void SaveServer(SavedServer server)
    {
        SavedServers saved = LoadServers();
        var list = saved.Servers.Where(s => s.ServerId != server.ServerId).Prepend(server).ToList();
        _settings.Write(ServersFile, new SavedServers(list, server.ServerId));
        Server = server;
    }

    private static string TokenKey(string serverId) => $"session:{serverId}";

    private static string ProfileTokenKey(string serverId, string profileId) => $"profile:{serverId}:{profileId}";
}
