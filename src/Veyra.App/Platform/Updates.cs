using System.Reflection;
using Velopack;
using Velopack.Sources;

namespace Veyra.App.Platform;

public enum UpdateState
{
    /// <summary>Running from a folder (not installed): updates come with the installer.</summary>
    NotInstalled,
    Idle,
    Checking,
    UpToDate,
    Downloading,
    ReadyToRestart,
    Failed,
}

/// <summary>
/// Checks GitHub Releases for a newer Veyra, downloads it in the background and applies it on restart
/// (Velopack). The repository and its read-only token are stamped into release builds by CI.
/// </summary>
public sealed class Updates
{
    private readonly UpdateManager? _manager;
    private UpdateInfo? _pending;

    public Updates()
    {
        string? repo = Metadata("VeyraUpdateRepo");
        string? token = Metadata("VeyraUpdateToken");
        if (string.IsNullOrEmpty(repo))
        {
            return;
        }

        try
        {
            var manager = new UpdateManager(new GithubSource(repo, string.IsNullOrEmpty(token) ? null : token, prerelease: false));
            _manager = manager.IsInstalled ? manager : null;
        }
#pragma warning disable CA1031 // An updater problem must never stop the app.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            Diagnostics.Log("Updates unavailable: " + ex.Message);
        }

        State = _manager is null ? UpdateState.NotInstalled : UpdateState.Idle;
    }

    public UpdateState State { get; private set; } = UpdateState.NotInstalled;

    /// <summary>The version waiting to be installed, when <see cref="State"/> is ready.</summary>
    public string? PendingVersion => _pending?.TargetFullRelease.Version.ToString();

    public string? LastError { get; private set; }

    public event EventHandler? Changed;

    /// <summary>Checks for and downloads an update. Safe to call repeatedly.</summary>
    public async Task CheckAsync()
    {
        if (_manager is null || State is UpdateState.Checking or UpdateState.Downloading or UpdateState.ReadyToRestart)
        {
            return;
        }

        try
        {
            Set(UpdateState.Checking);
            UpdateInfo? info = await _manager.CheckForUpdatesAsync();
            if (info is null)
            {
                Set(UpdateState.UpToDate);
                return;
            }

            Set(UpdateState.Downloading);
            await _manager.DownloadUpdatesAsync(info);
            _pending = info;
            Diagnostics.Log($"Update {PendingVersion} downloaded");
            Set(UpdateState.ReadyToRestart);
        }
#pragma warning disable CA1031
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LastError = ex.Message;
            Diagnostics.Log("Update check failed: " + ex);
            Set(UpdateState.Failed);
        }
    }

    /// <summary>Closes Veyra, installs the downloaded update and starts the new version.</summary>
    public void RestartToUpdate()
    {
        if (_manager is not null && _pending is not null)
        {
            _manager.ApplyUpdatesAndRestart(_pending.TargetFullRelease);
        }
    }

    private void Set(UpdateState state)
    {
        State = state;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private static string? Metadata(string key) =>
        typeof(Updates).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == key)?.Value;
}
