using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Veyra.Core.Auth;
using Veyra.Core.Models;
using Veyra.Core.Servers;
using Veyra.Presentation.Services;

namespace Veyra.Presentation.ViewModels;

/// <summary>Step of the sign-in flow the onboarding window shows.</summary>
public enum OnboardingStep
{
    Server,
    SignIn,
    Profiles,
}

/// <summary>Server → account → profile. Raises <see cref="Completed"/> once a profile is chosen.</summary>
public sealed partial class OnboardingViewModel : ViewModelBase, IDisposable
{
    private readonly AppSession _session;
    private readonly IUiDispatcher _ui;
    private CancellationTokenSource? _deviceLogin;
    private DeviceLoginStart? _deviceStart;

    public OnboardingViewModel(AppSession session, IUiDispatcher ui)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _ui = ui ?? throw new ArgumentNullException(nameof(ui));
        ServerAddress = session.Server?.BaseUrl ?? string.Empty;
        Username = session.Server?.Username ?? string.Empty;
    }

    public event EventHandler? Completed;

    [ObservableProperty]
    public partial OnboardingStep Step { get; set; }

    [ObservableProperty]
    public partial string ServerAddress { get; set; }

    [ObservableProperty]
    public partial string ServerName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Username { get; set; }

    [ObservableProperty]
    public partial string Password { get; set; } = string.Empty;

    /// <summary>The 8-digit code shown for "sign in with another device", e.g. "4821 7730".</summary>
    [ObservableProperty]
    public partial string? DeviceCode { get; set; }

    [ObservableProperty]
    public partial string? DeviceCodeUrl { get; set; }

    [ObservableProperty]
    public partial string? DeviceCodeStatus { get; set; }

    [ObservableProperty]
    public partial bool DeviceSignInAvailable { get; set; }

    [ObservableProperty]
    public partial ProfileChoice? PinProfile { get; set; }

    [ObservableProperty]
    public partial string Pin { get; set; } = string.Empty;

    /// <summary>Set when the server has no administrator yet; the web setup wizard opens instead.</summary>
    [ObservableProperty]
    public partial Uri? SetupUri { get; set; }

    public ObservableCollection<ProfileChoice> Profiles { get; } = [];

    public bool IsServerStep => Step == OnboardingStep.Server;

    public bool IsSignInStep => Step == OnboardingStep.SignIn;

    public bool IsProfilesStep => Step == OnboardingStep.Profiles;

    public bool HasDeviceCode => DeviceCode is not null;

    public bool IsPinPromptOpen => PinProfile is not null;

    public bool HasRecentServers => RecentServers.Count > 0;

    partial void OnStepChanged(OnboardingStep value)
    {
        OnPropertyChanged(nameof(IsServerStep));
        OnPropertyChanged(nameof(IsSignInStep));
        OnPropertyChanged(nameof(IsProfilesStep));
    }

    partial void OnDeviceCodeChanged(string? value) => OnPropertyChanged(nameof(HasDeviceCode));

    partial void OnPinProfileChanged(ProfileChoice? value) => OnPropertyChanged(nameof(IsPinPromptOpen));

    public ObservableCollection<SavedServer> RecentServers { get; } = [];

    /// <summary>Restores the previous session, or decides which step to show first.</summary>
    public async Task StartAsync()
    {
        foreach (SavedServer s in _session.LoadServers().Servers)
        {
            RecentServers.Add(s);
        }

        OnPropertyChanged(nameof(HasRecentServers));

        await RunAsync(async () =>
        {
            if (await _session.TryRestoreAsync())
            {
                ServerName = _session.Server!.Name;
                if (await _session.TryRestoreProfileAsync() is not null)
                {
                    Completed?.Invoke(this, EventArgs.Empty);
                    return;
                }

                await ShowProfilesAsync();
                return;
            }

            if (_session.HasServer)
            {
                ServerName = _session.Server!.Name;
                await ShowSignInAsync();
            }
        });
    }

    [RelayCommand]
    private async Task ConnectAsync()
    {
        SetupUri = null;
        await RunAsync(async () =>
        {
            using var connector = new ServerConnector(_session.Identity);
            ServerConnection connection = await connector.ConnectAsync(ServerAddress);
            if (connection.NeedsSetup)
            {
                SetupUri = connection.SetupUri;
                ErrorMessage = "This server isn't set up yet. Finish setup in your browser, then connect again.";
                return;
            }

            _session.UseServer(connection);
            ServerName = connection.Name;
            if (_session.Client.IsSignedIn && await TryResumeAsync())
            {
                return;
            }

            await ShowSignInAsync();
        });
    }

    [RelayCommand]
    private Task ConnectRecentAsync(SavedServer? server)
    {
        if (server is null)
        {
            return Task.CompletedTask;
        }

        ServerAddress = server.BaseUrl;
        return ConnectAsync();
    }

    [RelayCommand]
    private async Task SignInAsync()
    {
        if (string.IsNullOrWhiteSpace(Username) || string.IsNullOrEmpty(Password))
        {
            ErrorMessage = "Enter your username and password.";
            return;
        }

        bool ok = await RunAsync(() => _session.SignInAsync(Username, Password));
        Password = string.Empty;
        if (ok)
        {
            CancelDeviceSignIn();
            await ShowProfilesAsync();
        }
    }

    [RelayCommand]
    private async Task StartDeviceSignInAsync()
    {
        CancelDeviceSignIn();
        var cts = new CancellationTokenSource();
        _deviceLogin = cts;
        await RunAsync(async () =>
        {
            DeviceLoginStart start = await _session.Auth.StartDeviceLoginAsync(cts.Token);
            _deviceStart = start;
            DeviceCode = start.DisplayCode;
            DeviceCodeUrl = start.VerificationUriComplete;
            DeviceCodeStatus = $"On your phone or computer, open {start.VerificationUri} and enter this code.";
        });

        if (_deviceStart is not { } begun)
        {
            return;
        }

        try
        {
            DeviceLoginOutcome outcome = await _session.Auth.WaitForDeviceLoginAsync(begun,
                () => _ui.Post(() => DeviceCodeStatus = "Code opened. Approve the sign-in on your other device."), cts.Token);
            switch (outcome)
            {
                case DeviceLoginOutcome.Approved:
                    await RunAsync(() => _session.CompleteDeviceSignInAsync());
                    DeviceCode = null;
                    await ShowProfilesAsync();
                    break;
                case DeviceLoginOutcome.Denied:
                    DeviceCode = null;
                    ErrorMessage = "The sign-in was declined on the other device.";
                    break;
                case DeviceLoginOutcome.UpdateRequired:
                    DeviceCode = null;
                    ErrorMessage = "This server needs to be updated for code sign-in.";
                    break;
                default:
                    DeviceCode = null;
                    DeviceCodeStatus = null;
                    ErrorMessage = "The code expired. Get a new one to try again.";
                    break;
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    [RelayCommand]
    private void CancelDeviceSignIn()
    {
        if (_deviceLogin is { } cts)
        {
            cts.Cancel();
            cts.Dispose();
            _deviceLogin = null;
            if (_deviceStart is { } start)
            {
                _ = _session.Auth.CancelDeviceLoginAsync(start);
            }
        }

        _deviceStart = null;
        DeviceCode = null;
        DeviceCodeStatus = null;
    }

    [RelayCommand]
    private async Task ChooseProfileAsync(ProfileChoice? choice)
    {
        if (choice is null)
        {
            return;
        }

        if (choice.Profile.HasPin)
        {
            Pin = string.Empty;
            PinProfile = choice;
            return;
        }

        if (await RunAsync(() => _session.SelectProfileAsync(choice.Profile, null)))
        {
            Completed?.Invoke(this, EventArgs.Empty);
        }
    }

    [RelayCommand]
    private async Task SubmitPinAsync()
    {
        if (PinProfile is not { } choice)
        {
            return;
        }

        bool selected = false;
        await RunAsync(async () => selected = await _session.SelectProfileAsync(choice.Profile, Pin));
        Pin = string.Empty;
        if (selected)
        {
            PinProfile = null;
            Completed?.Invoke(this, EventArgs.Empty);
        }
        else if (!HasError)
        {
            ErrorMessage = "Incorrect PIN.";
        }
    }

    [RelayCommand]
    private void CancelPin()
    {
        PinProfile = null;
        Pin = string.Empty;
        ErrorMessage = null;
    }

    [RelayCommand]
    private void ChangeServer()
    {
        CancelDeviceSignIn();
        ErrorMessage = null;
        Step = OnboardingStep.Server;
    }

    [RelayCommand]
    private async Task SignOutAsync()
    {
        await RunAsync(() => _session.SignOutAsync());
        await ShowSignInAsync();
    }

    public void Dispose() => CancelDeviceSignIn();

    /// <summary>Opens the flow at the profile picker (Switch profile).</summary>
    public async Task ShowProfilesAsync()
    {
        ErrorMessage = null;
        Step = OnboardingStep.Profiles;
        Profiles.Clear();
        await RunAsync(async () =>
        {
            ProfileCollection result = await _session.Auth.ListProfilesAsync();
            foreach (Profile p in result.Items)
            {
                Profiles.Add(new ProfileChoice(p, _session.Image(p.AvatarUrl)));
            }

            if (result.Items.Count == 1 && !result.Items[0].HasPin && await _session.SelectProfileAsync(result.Items[0], null))
            {
                Completed?.Invoke(this, EventArgs.Empty);
            }
        });
    }

    private async Task ShowSignInAsync()
    {
        ErrorMessage = null;
        Step = OnboardingStep.SignIn;
        try
        {
            DeviceSignInAvailable = (await _session.Auth.GetDeviceLoginCapabilityAsync()).IsAvailable;
        }
        catch (Veyra.Core.Http.SiloApiException)
        {
            DeviceSignInAvailable = false;
        }
    }

    private async Task<bool> TryResumeAsync()
    {
        try
        {
            await _session.CompleteDeviceSignInAsync();
            await ShowProfilesAsync();
            return true;
        }
        catch (Veyra.Core.Http.SiloApiException)
        {
            return false;
        }
    }
}

public sealed class ProfileChoice(Profile profile, Uri? avatar)
{
    public Profile Profile { get; } = profile;

    public string Name => Profile.Name;

    public string Initial => Profile.Initial;

    public Uri? Avatar { get; } = avatar;

    public bool HasAvatar => Avatar is not null;

    public bool IsLocked => Profile.HasPin;

    public bool IsChild => Profile.IsChild;
}
