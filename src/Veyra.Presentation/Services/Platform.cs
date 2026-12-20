using Veyra.Core.Playback;

namespace Veyra.Presentation.Services;

/// <summary>Runs work on the UI thread.</summary>
public interface IUiDispatcher
{
    void Post(Action action);
}

/// <summary>Encrypted per-user storage for tokens (DPAPI on Windows).</summary>
public interface ISecretStore
{
    string? Read(string key);

    void Write(string key, string? value);
}

/// <summary>Plain per-user settings storage (JSON files under LocalAppData on Windows).</summary>
public interface ISettingsStore
{
    T? Read<T>(string name)
        where T : class;

    void Write<T>(string name, T value)
        where T : class;
}

/// <summary>Navigation targets of the app.</summary>
public abstract record Route;

public sealed record HomeRoute : Route;

public sealed record LibraryRoute(string LibraryId) : Route;

public sealed record DetailRoute(string ContentId, string? LibraryId = null) : Route;

public sealed record PersonRoute(string PersonId) : Route;

public sealed record SearchRoute(string? Query = null) : Route;

public sealed record SettingsRoute : Route;

public sealed record ForYouRoute : Route;

public sealed record CollectionRoute(string CollectionId, string? LibraryId, string Title, bool Personal = false) : Route;

public sealed record FavoritesRoute : Route;

public sealed record WatchlistRoute : Route;

public sealed record MyCollectionsRoute : Route;

public sealed record CalendarRoute : Route;

public sealed record NotificationsRoute : Route;

public sealed record RequestsRoute(string? Query = null) : Route;

public sealed record HistoryRoute(string? ContentId = null, string? Title = null) : Route;

public sealed record PlayerRoute(PlayRequest Request, bool Party = false) : Route;

public sealed record WatchPartyRoute : Route;

public interface INavigator
{
    void Navigate(Route route);

    void GoBack();

    /// <summary>Returns to the sign-in flow (server, account or profile).</summary>
    void ShowOnboarding();
}

/// <summary>Device facts the player advertises to the server.</summary>
public interface IDeviceInfo
{
    DeviceEnvironment Current();

    string OsVersion { get; }

    string DeviceName { get; }

    /// <summary>Folder for temporary subtitle files.</summary>
    string CacheDirectory { get; }
}

/// <summary>Local, device-only preferences.</summary>
public sealed record LocalPreferences
{
    public bool HardwareDecoding { get; init; } = true;

    public bool AudioPassthrough { get; init; }

    public bool ExclusiveAudio { get; init; }

    public int SeekStepSeconds { get; init; } = 10;

    public string IntroSkipMode { get; init; } = "ask";

    public string RecapSkipMode { get; init; } = "ask";

    public string CreditsSkipMode { get; init; } = "ask";

    /// <summary>Calendar filter: following, trending or all.</summary>
    public string CalendarFilter { get; init; } = "following";

    public bool AutoPlayNext { get; init; } = true;

    public int? MaxBitrateKbps { get; init; }

    public double PlayerVolume { get; init; } = 100;

    public bool StartPlayerFullScreen { get; init; }

    public SubtitleStyle Subtitles { get; init; } = new();

    /// <summary>Check for and download updates in the background.</summary>
    public bool AutoUpdate { get; init; } = true;

    /// <summary>How library Collections tabs are ordered (a <see cref="Veyra.Core.Catalog.CollectionSortMode"/> name).</summary>
    public string CollectionSort { get; init; } = nameof(Veyra.Core.Catalog.CollectionSortMode.Server);
}
