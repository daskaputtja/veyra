using Veyra.Core.Playback;
using Veyra.Presentation.Services;

namespace Veyra.Presentation.Playback;

/// <summary>
/// Sets the display up for each video before it loads (Windows HDR on for HDR, refresh rate to a multiple of
/// the frame rate) and puts it back when the player closes. Changes happen only before mpv opens a file, never
/// mid-playback, and the display is only ever put back to the state it was in before the player changed it.
/// Nothing here throws: a display that refuses to switch still plays.
/// </summary>
public sealed class DisplayMatcher
{
    /// <summary>How long a TV or monitor may blank while it resyncs after a switch, before playback starts.</summary>
    public static readonly TimeSpan DefaultSettleTime = TimeSpan.FromSeconds(2.5);

    private readonly IDisplayControl _display;
    private readonly Func<LocalPreferences> _preferences;
    private readonly Action<string> _log;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly object _lock = new();
    private readonly HashSet<string> _modeChangedOn = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _hdrTurnedOnFor = new(StringComparer.OrdinalIgnoreCase);

    public DisplayMatcher(IDisplayControl display, Func<LocalPreferences> preferences, Action<string> log,
        Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _display = display ?? throw new ArgumentNullException(nameof(display));
        _preferences = preferences ?? throw new ArgumentNullException(nameof(preferences));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _delay = delay ?? Task.Delay;
    }

    public TimeSpan SettleTime { get; init; } = DefaultSettleTime;

    /// <summary>True once the player has changed the display and not yet put it back.</summary>
    public bool HasChanges
    {
        get
        {
            lock (_lock)
            {
                return _modeChangedOn.Count > 0 || _hdrTurnedOnFor.Count > 0;
            }
        }
    }

    /// <summary>Runs before the player loads <paramref name="plan"/>'s stream.</summary>
    public async Task PrepareAsync(PlaybackPlan plan, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        LocalPreferences prefs = _preferences();
        HdrSwitching hdrMode = Enum.TryParse(prefs.HdrSwitching, out HdrSwitching h) ? h : HdrSwitching.Off;
        RefreshRateMatching rateMode = Enum.TryParse(prefs.RefreshRateMatching, out RefreshRateMatching r) ? r : RefreshRateMatching.Off;
        if (hdrMode == HdrSwitching.Off && rateMode == RefreshRateMatching.Off && !HasChanges)
        {
            return;
        }

        bool changed = false;
        try
        {
            changed = Match(plan, hdrMode, rateMode);
        }
#pragma warning disable CA1031 // A display that can't be switched must never stop playback.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            _log("Display: switching failed: " + ex.Message);
        }

        if (changed && SettleTime > TimeSpan.Zero)
        {
            await _delay(SettleTime, cancellationToken).ConfigureAwait(false);
        }
    }

    private bool Match(PlaybackPlan plan, HdrSwitching hdrMode, RefreshRateMatching rateMode)
    {
        bool changed = false;
        lock (_lock)
        {
            if (_display.Query() is not { } status)
            {
                _log("Display: can't read the display; leaving it as it is");
                return false;
            }

            changed |= MatchHdr(hdrMode, DynamicRanges.IsHdr(DynamicRanges.OfPlan(plan)), status);

            // Switching HDR can change the modes on offer (HDMI bandwidth), so read them again.
            if (changed && _display.Query() is { } after)
            {
                status = after;
            }

            changed |= MatchRefresh(rateMode, plan.Source?.FrameRate, status);
        }

        return changed;
    }

    /// <summary>Puts back whatever the player changed. Safe to call more than once and from any thread.</summary>
    public void Restore()
    {
        try
        {
            RestoreCore();
        }
#pragma warning disable CA1031 // Closing the player must not fail because a display couldn't be put back.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            _log("Display: restore failed: " + ex.Message);
        }
    }

    private void RestoreCore()
    {
        lock (_lock)
        {
            foreach (string device in _modeChangedOn)
            {
                _log(_display.RestoreMode(device) ? $"Display: refresh rate restored on {device}" : $"Display: couldn't restore the refresh rate on {device}");
            }

            foreach (string device in _hdrTurnedOnFor)
            {
                _log(_display.SetHdr(device, false) ? $"Display: HDR turned back off on {device}" : $"Display: couldn't turn HDR back off on {device}");
            }

            _modeChangedOn.Clear();
            _hdrTurnedOnFor.Clear();
        }
    }

    private bool MatchHdr(HdrSwitching mode, bool videoIsHdr, DisplayStatus status)
    {
        if (videoIsHdr && mode == HdrSwitching.Auto && status.HdrSupported && !status.HdrOn)
        {
            if (_display.SetHdr(status.DeviceName, true))
            {
                _hdrTurnedOnFor.Add(status.DeviceName);
                _log($"Display: HDR turned on for an HDR video on {status.DeviceName}");
                return true;
            }

            _log("Display: couldn't turn HDR on; the video will be tone-mapped");
            return false;
        }

        // An SDR video after an HDR one (next episode): undo only what the player did, never the viewer's own setting.
        if (!videoIsHdr && status.HdrOn && _hdrTurnedOnFor.Contains(status.DeviceName))
        {
            bool off = _display.SetHdr(status.DeviceName, false);
            _log(off ? "Display: HDR turned back off for an SDR video" : "Display: couldn't turn HDR back off");
            if (off)
            {
                _hdrTurnedOnFor.Remove(status.DeviceName);
            }

            return off;
        }

        return false;
    }

    private bool MatchRefresh(RefreshRateMatching mode, double? fps, DisplayStatus status)
    {
        if (RefreshRateMatcher.Choose(mode, fps, status.Current, status.Modes) is not { } target)
        {
            if (mode != RefreshRateMatching.Off)
            {
                // Say why nothing changed, with what the display offers, so a report from real hardware explains itself.
                string offered = string.Join(", ", status.Modes
                    .Where(m => m.Width == status.Current.Width && m.Height == status.Current.Height)
                    .Select(m => m.RefreshHz).Distinct().Order()
                    .Select(hz => hz.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)));
                string rate = fps is { } f ? f.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) + " fps" : "unknown frame rate";
                _log($"Display: staying at {status.Current} for {rate} ({mode}); rates offered at this resolution: {offered}");
            }

            return false;
        }

        if (!_display.SetMode(status.DeviceName, target))
        {
            _log($"Display: couldn't switch to {target}");
            return false;
        }

        _modeChangedOn.Add(status.DeviceName);
        _log($"Display: {status.Current} -> {target} for {fps?.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)} fps");
        return true;
    }
}
