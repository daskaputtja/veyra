using System.Net;
using Veyra.Core.Http;
using Veyra.Core.Models;

namespace Veyra.Core.Auth;

/// <summary>Account sign-in, sign-out, device-code sign-in and profile selection for one server.</summary>
public sealed class AuthService(SiloClient client, TimeProvider? time = null)
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    public SiloClient Client { get; } = client;

    public Task<SignInProviders> GetProvidersAsync(CancellationToken cancellationToken = default) =>
        Client.GetAsync<SignInProviders>("/api/v2/auth/providers", AuthMode.None, cancellationToken);

    /// <summary>Password sign-in. Never retried automatically: each attempt counts toward the lockout.</summary>
    public async Task<Account> LoginAsync(string username, string password, CancellationToken cancellationToken = default)
    {
        TokenPair pair = await Client.SendAsync<TokenPair>(HttpMethod.Post, "/api/v2/auth/login",
            new LoginBody(username.Trim(), password), AuthMode.None, singleAttempt: true, cancellationToken).ConfigureAwait(false);
        Client.SetTokens(Client.CreateTokens(pair.AccessToken, pair.RefreshToken, pair.ExpiresIn));
        return pair.User ?? await GetAccountAsync(cancellationToken).ConfigureAwait(false);
    }

    public Task<Account> GetAccountAsync(CancellationToken cancellationToken = default) =>
        Client.GetAsync<Account>("/api/v2/account/me", AuthMode.Account, cancellationToken);

    /// <summary>Revokes the session on the server (best effort) and always clears it locally.</summary>
    public async Task LogoutAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            if (Client.IsSignedIn)
            {
                await Client.SendAsync(HttpMethod.Post, "/api/v2/auth/logout", null, AuthMode.Account, singleAttempt: true,
                    cancellationToken).ConfigureAwait(false);
            }
        }
        catch (SiloApiException)
        {
            // Local sign-out wins regardless.
        }
        catch (HttpRequestException)
        {
        }
        finally
        {
            Client.SetTokens(null);
        }
    }

    public async Task<DeviceLoginCapability> GetDeviceLoginCapabilityAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            return await Client.GetAsync<DeviceLoginCapability>("/api/v2/auth/device/capability", AuthMode.None, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (SiloApiException ex) when (ex.Status is HttpStatusCode.NotFound or HttpStatusCode.NotImplemented)
        {
            return new DeviceLoginCapability("unsupported", false, false, false);
        }
    }

    public Task<DeviceLoginStart> StartDeviceLoginAsync(CancellationToken cancellationToken = default) =>
        Client.SendAsync<DeviceLoginStart>(HttpMethod.Post, "/api/v2/auth/device/start",
            new DeviceStartBody(Client.Identity.DeviceName, "Windows"), AuthMode.None, singleAttempt: true, cancellationToken);

    /// <summary>
    /// Polls a device sign-in until it is approved (tokens installed, returns the result), declined,
    /// expired, or cancelled. <paramref name="onOpened"/> fires when the approver has opened the code.
    /// </summary>
    public async Task<DeviceLoginOutcome> WaitForDeviceLoginAsync(DeviceLoginStart start, Action? onOpened = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(start);
        DateTimeOffset deadline = _time.GetUtcNow() + TimeSpan.FromSeconds(Math.Max(30, start.ExpiresIn));
        TimeSpan wait = TimeSpan.Zero;
        TimeSpan backoff = TimeSpan.FromSeconds(Math.Max(1, start.Interval));
        bool openedReported = false;

        while (true)
        {
            if (wait > TimeSpan.Zero)
            {
                await Task.Delay(wait, _time, cancellationToken).ConfigureAwait(false);
            }

            if (_time.GetUtcNow() >= deadline)
            {
                return DeviceLoginOutcome.Expired;
            }

            DeviceLoginPoll poll;
            try
            {
                poll = await Client.SendAsync<DeviceLoginPoll>(HttpMethod.Post, "/api/v2/auth/device/poll",
                    new DevicePollBody(start.DeviceCode), AuthMode.None, singleAttempt: true, cancellationToken).ConfigureAwait(false);
                backoff = TimeSpan.FromSeconds(Math.Max(1, start.Interval));
            }
            catch (SiloApiException ex) when ((int)ex.Status is 0 or 408 or 429 or >= 500)
            {
                wait = backoff;
                backoff = TimeSpan.FromSeconds(Math.Min(30, backoff.TotalSeconds * 2));
                continue;
            }
            catch (HttpRequestException)
            {
                wait = backoff;
                backoff = TimeSpan.FromSeconds(Math.Min(30, backoff.TotalSeconds * 2));
                continue;
            }
            catch (SiloApiException ex) when (ex.Status is HttpStatusCode.Gone or HttpStatusCode.UpgradeRequired)
            {
                return DeviceLoginOutcome.UpdateRequired;
            }
            catch (SiloApiException)
            {
                return DeviceLoginOutcome.Expired;
            }

            switch (poll.Status)
            {
                case "approved" when poll.Tokens is { } tokens:
                    Client.SetTokens(Client.CreateTokens(tokens.AccessToken, tokens.RefreshToken, tokens.ExpiresIn));
                    if (!string.IsNullOrEmpty(poll.ProfileId))
                    {
                        Client.Profile = new ProfileProof(poll.ProfileId, string.IsNullOrEmpty(poll.ProfileToken) ? null : poll.ProfileToken);
                    }

                    return DeviceLoginOutcome.Approved;
                case "approved":
                    return DeviceLoginOutcome.Expired;
                case "denied":
                    return DeviceLoginOutcome.Denied;
                case "pending":
                    if (poll.Opened && !openedReported)
                    {
                        openedReported = true;
                        onOpened?.Invoke();
                    }

                    if (poll.ExpiresAt is { } serverExpiry)
                    {
                        // Convert the server's clock to ours using the start answer's pair, then only ever extend.
                        DateTimeOffset local = serverExpiry - (start.ExpiresAt - deadline);
                        if (local > deadline)
                        {
                            deadline = local;
                        }
                    }

                    wait = TimeSpan.FromSeconds(Math.Max(1, poll.PollAfter ?? start.Interval));
                    continue;
                default:
                    return DeviceLoginOutcome.Expired;
            }
        }
    }

    public async Task CancelDeviceLoginAsync(DeviceLoginStart start, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(start);
        try
        {
            await Client.SendAsync(HttpMethod.Post, "/api/v2/auth/device/cancel", new DevicePollBody(start.DeviceCode),
                AuthMode.None, singleAttempt: true, cancellationToken).ConfigureAwait(false);
        }
        catch (SiloApiException)
        {
            // Best effort: the code expires on its own.
        }
    }

    public Task<ProfileCollection> ListProfilesAsync(CancellationToken cancellationToken = default) =>
        Client.GetAsync<ProfileCollection>("/api/v2/profiles", AuthMode.Account, cancellationToken);

    /// <summary>Selects an unlocked profile: no server call, the client just starts sending its id.</summary>
    public void SelectProfile(Profile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        if (profile.HasPin)
        {
            throw new InvalidOperationException("This profile needs its PIN; use VerifyPinAndSelectAsync.");
        }

        Client.Profile = new ProfileProof(profile.Id, null);
    }

    /// <summary>
    /// Verifies a profile PIN (account credentials only, never retried) and selects the profile on success.
    /// Returns false for a wrong PIN; throws <see cref="SiloApiException"/> with <c>rate_limited</c> when locked out.
    /// </summary>
    public async Task<bool> VerifyPinAndSelectAsync(Profile profile, string pin, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profile);
        PinVerification result = await Client.SendAsync<PinVerification>(HttpMethod.Post,
            $"/api/v2/profiles/{Uri.EscapeDataString(profile.Id)}/verify-pin", new PinBody(pin), AuthMode.Account,
            singleAttempt: true, cancellationToken).ConfigureAwait(false);
        if (!result.Valid || string.IsNullOrWhiteSpace(result.ProfileToken))
        {
            return false;
        }

        Client.Profile = new ProfileProof(profile.Id, result.ProfileToken);
        return true;
    }

    private sealed record LoginBody(string Username, string Password);

    private sealed record DeviceStartBody(string DeviceName, string DevicePlatform);

    private sealed record DevicePollBody(string DeviceCode);

    private sealed record PinBody(string Pin);
}

public enum DeviceLoginOutcome
{
    Approved,
    Denied,
    Expired,
    UpdateRequired,
}
