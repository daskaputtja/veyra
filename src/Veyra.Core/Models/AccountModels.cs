namespace Veyra.Core.Models;

/// <summary><c>GET /api/v2/system/info</c>.</summary>
public sealed record SystemInfo(string? ServerVersion, int ApiMajor, string? ContractDigest, string? RequestOrigin);

/// <summary><c>GET /api/v2/system/setup</c>.</summary>
public sealed record SetupStatus(bool NeedsSetup, bool WizardCompleted);

/// <summary><c>GET /api/v2/system/identity</c>.</summary>
public sealed record ServerIdentity(string ServerId);

/// <summary><c>GET /api/v2/theme/branding</c> (only the fields the client uses).</summary>
public sealed record ServerBranding(string? ServerName);

public sealed record Account(
    string Id,
    string Username,
    string? Email,
    string Role,
    IReadOnlyList<string>? Permissions,
    bool DownloadAllowed,
    bool PasswordChangeRequired)
{
    public bool IsAdmin => string.Equals(Role, "admin", StringComparison.OrdinalIgnoreCase);
}

/// <summary>Login, signup and device sign-in answer.</summary>
public sealed record TokenPair(string AccessToken, string RefreshToken, long ExpiresIn, Account? User);

public sealed record SignInProvider(string Id, string DisplayName, bool Default, string Mode, string? IconUrl);

public sealed record SignInProviders(IReadOnlyList<SignInProvider> Items, bool PasswordLogin);

public sealed record DeviceLoginCapability(string State, bool Cancel, bool OpenedSignal, bool SessionBinding)
{
    public bool IsAvailable => State == "available";
}

public sealed record DeviceLoginStart(
    string DeviceCode,
    string UserCode,
    string VerificationUri,
    string VerificationUriComplete,
    DateTimeOffset ExpiresAt,
    int ExpiresIn,
    int Interval)
{
    /// <summary>The 8-digit code as shown to people: "4821 7730".</summary>
    public string DisplayCode => UserCode.Replace('-', ' ');
}

public sealed record DeviceLoginPoll(
    string Status,
    int? PollAfter,
    bool Opened,
    DateTimeOffset? ExpiresAt,
    string? ProfileId,
    string? ProfileToken,
    TokenPair? Tokens);

public sealed record Profile(
    string Id,
    string Name,
    string? Avatar,
    string? AvatarUrl,
    bool HasPin,
    bool IsChild,
    bool IsPrimary,
    string? MaxContentRating,
    string? QualityPreference,
    string? Language,
    string? SubtitleLanguage,
    string? SubtitleMode,
    bool ShowForcedSubtitles,
    bool AutoSkipIntro,
    bool AutoSkipCredits,
    bool AutoSkipRecap,
    bool AutoPlayNextPreview,
    string? MaxPlaybackQuality,
    bool? RequestsAllowed)
{
    public string Initial => string.IsNullOrEmpty(Name) ? "?" : Name[..1].ToUpperInvariant();
}

public sealed record ProfileCollection(IReadOnlyList<Profile> Items, int? MaxProfiles);

public sealed record PinVerification(bool Valid, string? ProfileToken);
