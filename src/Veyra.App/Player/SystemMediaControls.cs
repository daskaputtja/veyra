using System.ComponentModel;
using Microsoft.UI.Dispatching;
using Veyra.App.Platform;
using Veyra.Presentation.Images;
using Veyra.Presentation.ViewModels;
using Windows.Graphics.Imaging;
using Windows.Media;
using Windows.Media.Playback;
using Windows.Storage.Streams;

namespace Veyra.App.Player;

/// <summary>
/// Connects the player to Windows' system media controls: the keyboard and headset media keys work
/// even when Veyra isn't focused, and the media overlay (volume flyout, lock screen) shows the title,
/// artwork and a seekable timeline.
/// </summary>
/// <remarks>
/// A desktop app gets a controls session from a <see cref="MediaPlayer"/>; this one never plays
/// anything (mpv does), it only lends its session. Its command manager is disabled so Windows
/// doesn't try to drive it.
/// </remarks>
internal sealed partial class SystemMediaControls : IDisposable
{
    private const int ArtworkWidth = 400;

    private readonly MediaPlayer _host = new();
    private readonly SystemMediaTransportControls _controls;
    private readonly PlayerViewModel _player;
    private readonly DispatcherQueue _ui;
    private readonly CancellationTokenSource _closing = new();
    private long _lastTimelineTick;
    private long _lastLocalMediaKey;
    private Uri? _artworkShown;
    private bool _disposed;

    public SystemMediaControls(PlayerViewModel player, DispatcherQueue ui)
    {
        _player = player;
        _ui = ui;
        _host.CommandManager.IsEnabled = false;
        _controls = _host.SystemMediaTransportControls;
        _controls.IsEnabled = true;
        _controls.IsPlayEnabled = true;
        _controls.IsPauseEnabled = true;
        _controls.IsNextEnabled = player.HasUpNext;
        _controls.ButtonPressed += OnButtonPressed;
        _controls.PlaybackPositionChangeRequested += OnPositionChangeRequested;
        _player.PropertyChanged += OnPlayerChanged;
        UpdateDisplay();
        UpdateStatus();
    }

    /// <summary>
    /// The player window handled a media key itself (it had focus). Windows may deliver the same key to the
    /// controls session as well, and acting twice would pause and immediately resume.
    /// </summary>
    public void NoteLocalMediaKey() => _lastLocalMediaKey = Environment.TickCount64;

    private bool JustHandledLocally => Environment.TickCount64 - _lastLocalMediaKey < 500;

    private void OnButtonPressed(SystemMediaTransportControls sender, SystemMediaTransportControlsButtonPressedEventArgs args)
    {
        SystemMediaTransportControlsButton button = args.Button;
        _ui.TryEnqueue(() =>
        {
            if (_disposed)
            {
                return;
            }

            switch (button)
            {
                case SystemMediaTransportControlsButton.Play when _player.IsPaused && !JustHandledLocally:
                case SystemMediaTransportControlsButton.Pause when !_player.IsPaused && !JustHandledLocally:
                    _player.TogglePauseCommand.Execute(null);
                    break;
                case SystemMediaTransportControlsButton.Next when _player.HasUpNext && !JustHandledLocally:
                    _player.PlayNextCommand.Execute(null);
                    break;
            }
        });
    }

    private void OnPositionChangeRequested(SystemMediaTransportControls sender, PlaybackPositionChangeRequestedEventArgs args)
    {
        double seconds = args.RequestedPlaybackPosition.TotalSeconds;
        _ui.TryEnqueue(() =>
        {
            if (!_disposed)
            {
                _ = _player.SeekToAsync(seconds);
            }
        });
    }

    private void OnPlayerChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        switch (e.PropertyName)
        {
            case nameof(PlayerViewModel.Title) or nameof(PlayerViewModel.Subtitle) or nameof(PlayerViewModel.ArtworkUri):
                UpdateDisplay();
                break;
            case nameof(PlayerViewModel.IsPaused):
                UpdateStatus();
                UpdateTimeline(force: true);
                break;
            case nameof(PlayerViewModel.HasUpNext):
                _controls.IsNextEnabled = _player.HasUpNext;
                break;
            case nameof(PlayerViewModel.Position) or nameof(PlayerViewModel.Duration):
                UpdateTimeline(force: false);
                break;
        }
    }

    private void UpdateStatus() =>
        _controls.PlaybackStatus = _player.IsPaused ? MediaPlaybackStatus.Paused : MediaPlaybackStatus.Playing;

    private void UpdateTimeline(bool force)
    {
        long now = Environment.TickCount64;
        if (_player.Duration <= 0 || (!force && now - _lastTimelineTick < 5000))
        {
            return;
        }

        _lastTimelineTick = now;
        TimeSpan end = TimeSpan.FromSeconds(_player.Duration);
        _controls.UpdateTimelineProperties(new SystemMediaTransportControlsTimelineProperties
        {
            StartTime = TimeSpan.Zero,
            MinSeekTime = TimeSpan.Zero,
            Position = TimeSpan.FromSeconds(Math.Clamp(_player.Position, 0, _player.Duration)),
            MaxSeekTime = end,
            EndTime = end,
        });
    }

    private void UpdateDisplay()
    {
        SystemMediaTransportControlsDisplayUpdater display = _controls.DisplayUpdater;
        display.Type = MediaPlaybackType.Video;
        display.VideoProperties.Title = _player.Title;
        display.VideoProperties.Subtitle = _player.Subtitle;
        display.Update();

        if (_player.ArtworkUri is { } art && art != _artworkShown)
        {
            _artworkShown = art;
            _ = LoadArtworkAsync(art);
        }
    }

    /// <summary>Server artwork is often WebP, which the overlay may not draw; decode it ourselves and hand over a PNG.</summary>
    private async Task LoadArtworkAsync(Uri uri)
    {
        try
        {
            DecodedImage? image = await RemoteImage.Loader.LoadAsync(uri, ArtworkWidth, _closing.Token).ConfigureAwait(true);
            if (image is null || _disposed || uri != _artworkShown)
            {
                return;
            }

            var png = new InMemoryRandomAccessStream();
            BitmapEncoder encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, png);
            encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, (uint)image.Width, (uint)image.Height, 96, 96, image.Pixels);
            await encoder.FlushAsync();
            png.Seek(0);
            if (_disposed)
            {
                png.Dispose();
                return;
            }

            _controls.DisplayUpdater.Thumbnail = RandomAccessStreamReference.CreateFromStream(png);
            _controls.DisplayUpdater.Update();
        }
        catch (OperationCanceledException)
        {
        }
#pragma warning disable CA1031 // Artwork in the overlay is cosmetic; never let it disturb playback.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            Diagnostics.Log("Media controls: artwork failed: " + ex.Message);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _closing.Cancel();
        _player.PropertyChanged -= OnPlayerChanged;
        _controls.ButtonPressed -= OnButtonPressed;
        _controls.PlaybackPositionChangeRequested -= OnPositionChangeRequested;
        try
        {
            _controls.PlaybackStatus = MediaPlaybackStatus.Closed;
            _controls.DisplayUpdater.ClearAll();
            _controls.IsEnabled = false;
        }
#pragma warning disable CA1031 // Tearing down the overlay must not stop the player closing.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            Diagnostics.Log("Media controls: close failed: " + ex.Message);
        }

        _host.Dispose();
        _closing.Dispose();
    }
}
