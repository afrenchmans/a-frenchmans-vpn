using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.Input;
using VpnClient.Contracts;
using VpnClient.Core.SplitTunneling;
using VpnClient.UI.Models;
using VpnClient.UI.Services;
using Wpf.Ui.Controls;

namespace VpnClient.UI.ViewModels;

public sealed class SplitTunnelingSnapshot
{
    public bool Enabled { get; init; }

    public SplitTunnelProfile? Profile { get; init; }

    public List<SplitTunnelProfile> Profiles { get; init; } = [];
}

public sealed class ProgramsViewModel : ViewModelBase
{
    private readonly IpcService _ipc;
    private readonly AppIconService _icons;
    private readonly LocalizationService _loc = LocalizationService.Instance;

    private bool _isEnabled;
    private SplitTunnelProfile? _selectedProfile;
    private string _mode = nameof(SplitTunnelMode.AllThroughVpnExceptSelected);
    private bool _isBusy;
    private string _renameProfileName = string.Empty;
    private string _appSearchText = string.Empty;
    private string _profileSearchText = string.Empty;
    private string _newProfileName = string.Empty;
    private string _domainValue = string.Empty;
    private string _domainType = nameof(DomainMatchType.Domain);
    private string _ipValue = string.Empty;
    private string _manualExePath = string.Empty;
    private string _ruleMatchType = nameof(AppMatchType.ProcessName);
    private string _ruleValue = string.Empty;
    private string _ruleDisplayName = string.Empty;
    private ApplicationInfo? _selectedApplication;
    private string _appDiscoveryFilter = AllApps;
    private SplitTunnelUpdateResult? _lastRuleUpdate;
    private string _ruleUpdateMessage = string.Empty;
    private CancellationTokenSource? _operationCts;

    public const string AllApps = "All";
    public const string RunningApps = "Running";
    public const string InstalledApps = "Installed";
    public const string PackagedApps = "Packaged";

    public ProgramsViewModel(IpcService ipc, AppIconService icons)
    {
        _ipc = ipc;
        _icons = icons;

        RefreshCommand = new AsyncRelayCommand(RefreshAsync, () => !IsBusy);
        RefreshAppsCommand = new AsyncRelayCommand(RefreshAllAppsAsync, () => !IsBusy);
        SetEnabledCommand = new AsyncRelayCommand<bool>(SetEnabledAsync, _ => !IsBusy);
        SetModeCommand = new AsyncRelayCommand<string>(SetModeAsync, _ => !IsBusy);
        SelectProfileCommand = new AsyncRelayCommand<string>(SelectProfileAsync, _ => !IsBusy);
        CreateProfileCommand = new AsyncRelayCommand(CreateProfileAsync, () => !string.IsNullOrWhiteSpace(NewProfileName) && !IsBusy);
        CloneProfileCommand = new AsyncRelayCommand(CloneProfileAsync, () => SelectedProfile is not null && !IsBusy);
        SaveProfileCommand = new AsyncRelayCommand(SaveProfileAsync, () => SelectedProfile is not null && !IsBusy);
        DeleteProfileCommand = new AsyncRelayCommand(DeleteProfileAsync, () => SelectedProfile is not null && !IsBusy);
        AddApplicationCommand = new AsyncRelayCommand<ApplicationInfo>(AddApplicationAsync, _ => SelectedProfile is not null && !IsBusy);
        AddManualAppCommand = new AsyncRelayCommand(AddManualAppAsync, () => SelectedProfile is not null && !string.IsNullOrWhiteSpace(ManualExePath) && !IsBusy);
        AddManualAppPathsCommand = new AsyncRelayCommand<IEnumerable<string>>(AddManualAppPathsAsync, _ => SelectedProfile is not null && !IsBusy);
        AddRuleCommand = new AsyncRelayCommand(AddRuleAsync, () => SelectedProfile is not null && !string.IsNullOrWhiteSpace(RuleValue) && !IsBusy);
        RemoveRuleCommand = new AsyncRelayCommand<AppRule>(RemoveRuleAsync, _ => SelectedProfile is not null && !IsBusy);
        AddDomainCommand = new AsyncRelayCommand(AddDomainEntryAsync, () => SelectedProfile is not null && !string.IsNullOrWhiteSpace(DomainValue) && !IsBusy);
        RemoveDomainCommand = new AsyncRelayCommand<DomainRule>(RemoveDomainAsync, _ => SelectedProfile is not null && !IsBusy);
        AddIpCommand = new AsyncRelayCommand(AddIpAsync, () => SelectedProfile is not null && !string.IsNullOrWhiteSpace(IpValue) && !IsBusy);
        RemoveIpCommand = new AsyncRelayCommand<string>(RemoveIpAsync, _ => SelectedProfile is not null && !IsBusy);
        SetLanBypassCommand = new AsyncRelayCommand<bool>(SetLanBypassAsync, _ => SelectedProfile is not null && !IsBusy);
        ReloadCommand = new AsyncRelayCommand(ReloadAsync, () => !IsBusy);
        CancelCommand = new RelayCommand(Cancel);
    }

    public ObservableCollection<SplitTunnelProfile> Profiles { get; } = [];

    public ObservableCollection<SplitTunnelProfile> FilteredProfiles { get; } = [];

    public ObservableCollection<ApplicationInfo> RunningApplications { get; } = [];

    public ObservableCollection<ApplicationInfo> InstalledApplications { get; } = [];

    public ObservableCollection<ApplicationInfo> FilteredApplications { get; } = [];

    public ObservableCollection<string> MatchTypes { get; } =
    [
        nameof(AppMatchType.ProcessName),
        nameof(AppMatchType.ProcessPath),
        nameof(AppMatchType.ProcessPathRegex),
    ];

    public ObservableCollection<string> DomainTypes { get; } =
    [
        nameof(DomainMatchType.Domain),
        nameof(DomainMatchType.DomainSuffix),
        nameof(DomainMatchType.DomainKeyword),
        nameof(DomainMatchType.DomainRegex),
    ];

    public ObservableCollection<string> Modes { get; } =
    [
        nameof(SplitTunnelMode.OnlySelectedThroughVpn),
        nameof(SplitTunnelMode.AllThroughVpnExceptSelected),
    ];

    public ObservableCollection<string> DiscoveryFilters { get; } = [AllApps, RunningApps, InstalledApps, PackagedApps];

    public IAsyncRelayCommand RefreshCommand { get; }

    public IAsyncRelayCommand RefreshAppsCommand { get; }

    public IAsyncRelayCommand<bool> SetEnabledCommand { get; }

    public IAsyncRelayCommand<string> SetModeCommand { get; }

    public IAsyncRelayCommand<string> SelectProfileCommand { get; }

    public IAsyncRelayCommand CreateProfileCommand { get; }

    public IAsyncRelayCommand CloneProfileCommand { get; }

    public IAsyncRelayCommand SaveProfileCommand { get; }

    public IAsyncRelayCommand DeleteProfileCommand { get; }

    public IAsyncRelayCommand<ApplicationInfo> AddApplicationCommand { get; }

    public IAsyncRelayCommand AddManualAppCommand { get; }

    public IAsyncRelayCommand<IEnumerable<string>> AddManualAppPathsCommand { get; }

    public IAsyncRelayCommand AddRuleCommand { get; }

    public IAsyncRelayCommand<AppRule> RemoveRuleCommand { get; }

    public IAsyncRelayCommand AddDomainCommand { get; }

    public IAsyncRelayCommand<DomainRule> RemoveDomainCommand { get; }

    public IAsyncRelayCommand AddIpCommand { get; }

    public IAsyncRelayCommand<string> RemoveIpCommand { get; }

    public IAsyncRelayCommand<bool> SetLanBypassCommand { get; }

    public IAsyncRelayCommand ReloadCommand { get; }

    public IRelayCommand CancelCommand { get; }

    public bool IsEnabled
    {
        get => _isEnabled;
        private set => SetProperty(ref _isEnabled, value);
    }

    public SplitTunnelProfile? SelectedProfile
    {
        get => _selectedProfile;
        private set
        {
            if (SetProperty(ref _selectedProfile, value))
            {
                Mode = value?.Mode.ToString() ?? nameof(SplitTunnelMode.AllThroughVpnExceptSelected);
                OnPropertyChanged(nameof(SelectedProfileName));
                OnPropertyChanged(nameof(ProfileApps));
                OnPropertyChanged(nameof(ProfileDomains));
                OnPropertyChanged(nameof(ProfileIpCidrs));
                OnPropertyChanged(nameof(LanBypass));
                OnPropertyChanged(nameof(IncludeKnownHelpers));
                OnPropertyChanged(nameof(BanksDirectSelected));
                NotifyCommandsChanged();
            }
        }
    }

    public string SelectedProfileName => SelectedProfile?.Name ?? _loc.T("NoData");

    public string? SelectedProfileId => SelectedProfile?.Id;

    public IReadOnlyList<AppRule> ProfileApps => SelectedProfile?.Apps ?? [];

    public IReadOnlyList<DomainRule> ProfileDomains => SelectedProfile?.Domains ?? [];

    public IReadOnlyList<string> ProfileIpCidrs => SelectedProfile?.IpCidrs ?? [];

    public bool LanBypass => SelectedProfile?.LanBypass ?? true;

    public bool IncludeKnownHelpers => SelectedProfile?.IncludeKnownHelpers ?? true;

    public bool BanksDirectSelected =>
        string.Equals(SelectedProfile?.Id, BuiltInSplitTunnelProfiles.BanksDirect.Id, StringComparison.Ordinal)
        || string.Equals(SelectedProfile?.Name, BuiltInSplitTunnelProfiles.BanksDirect.Name, StringComparison.OrdinalIgnoreCase);

    public string Mode
    {
        get => _mode;
        set => SetProperty(ref _mode, value);
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                NotifyCommandsChanged();
            }
        }
    }

    public string RenameProfileName
    {
        get => _renameProfileName;
        set => SetProperty(ref _renameProfileName, value);
    }

    public string AppSearchText
    {
        get => _appSearchText;
        set
        {
            if (SetProperty(ref _appSearchText, value))
            {
                RebuildApplicationFilter();
                _ = RefreshAllAppsAsync();
            }
        }
    }

    public string ProfileSearchText
    {
        get => _profileSearchText;
        set
        {
            if (SetProperty(ref _profileSearchText, value))
            {
                RebuildProfileFilter();
            }
        }
    }

    public string NewProfileName
    {
        get => _newProfileName;
        set
        {
            if (SetProperty(ref _newProfileName, value))
            {
                CreateProfileCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public string DomainValue
    {
        get => _domainValue;
        set
        {
            if (SetProperty(ref _domainValue, value))
            {
                AddDomainCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public string DomainType
    {
        get => _domainType;
        set => SetProperty(ref _domainType, value);
    }

    public string IpValue
    {
        get => _ipValue;
        set
        {
            if (SetProperty(ref _ipValue, value))
            {
                AddIpCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public string ManualExePath
    {
        get => _manualExePath;
        set
        {
            if (SetProperty(ref _manualExePath, value))
            {
                AddManualAppCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public string RuleMatchType
    {
        get => _ruleMatchType;
        set => SetProperty(ref _ruleMatchType, value);
    }

    public string RuleValue
    {
        get => _ruleValue;
        set
        {
            if (SetProperty(ref _ruleValue, value))
            {
                AddRuleCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public string RuleDisplayName
    {
        get => _ruleDisplayName;
        set => SetProperty(ref _ruleDisplayName, value);
    }

    public ApplicationInfo? SelectedApplication
    {
        get => _selectedApplication;
        set
        {
            if (SetProperty(ref _selectedApplication, value) && value is not null)
            {
                // Для ручного добавления / match type заполняем поля из приложения.
                if (!string.IsNullOrWhiteSpace(value.ExePath))
                {
                    RuleValue = value.ExePath!;
                    RuleMatchType = nameof(AppMatchType.ProcessPath);
                }
                else
                {
                    RuleValue = value.ProcessName;
                    RuleMatchType = nameof(AppMatchType.ProcessName);
                }

                if (string.IsNullOrWhiteSpace(RuleDisplayName))
                {
                    RuleDisplayName = value.DisplayName;
                }
            }
        }
    }

    public string AppDiscoveryFilter
    {
        get => _appDiscoveryFilter;
        set
        {
            if (SetProperty(ref _appDiscoveryFilter, value))
            {
                RebuildApplicationFilter();
            }
        }
    }

    public SplitTunnelUpdateResult? LastRuleUpdate
    {
        get => _lastRuleUpdate;
        private set => SetProperty(ref _lastRuleUpdate, value);
    }

    public string RuleUpdateMessage
    {
        get => _ruleUpdateMessage;
        private set
        {
            if (SetProperty(ref _ruleUpdateMessage, value))
            {
                OnPropertyChanged(nameof(HasRuleUpdateMessage));
                OnPropertyChanged(nameof(RuleUpdateSeverity));
            }
        }
    }

    public bool HasRuleUpdateMessage => !string.IsNullOrWhiteSpace(RuleUpdateMessage);

    public InfoBarSeverity RuleUpdateSeverity => StructuralRestartWarning ? InfoBarSeverity.Warning : InfoBarSeverity.Success;

    public bool StructuralRestartWarning =>
        LastRuleUpdate?.Outcome is SplitTunnelUpdateOutcome.RestartRequired or SplitTunnelUpdateOutcome.RestartedConnectionsReset
        || LastRuleUpdate?.ExistingConnectionsPreserved == false
            && LastRuleUpdate.Outcome == SplitTunnelUpdateOutcome.RestartedConnectionsReset;

    public bool NoDisconnectForRuleSet =>
        LastRuleUpdate?.Outcome == SplitTunnelUpdateOutcome.RuleSetOnlyNoRestart
        || LastRuleUpdate?.Outcome == SplitTunnelUpdateOutcome.NotConnected;

    public Func<AppRule, AppRule?>? AppRuleEditor { get; set; }

    public AppIconService Icons => _icons;

    public async Task RefreshAsync()
    {
        if (IsBusy)
        {
            return;
        }

        await RunAsync(RefreshCoreAsync).ConfigureAwait(true);
    }

    private async Task RefreshCoreAsync(CancellationToken token)
    {
        var snapshot = await _ipc.SendAsync<SplitTunnelingSnapshot>(IpcCommands.GetSplitTunneling, cancellationToken: token).ConfigureAwait(true)
            ?? new SplitTunnelingSnapshot();
        IsEnabled = snapshot.Enabled;
        ReplaceProfiles(snapshot.Profiles.Count > 0 ? snapshot.Profiles : snapshot.Profile is null ? [] : [snapshot.Profile]);
        var activeId = snapshot.Profile?.Id;
        SelectedProfile = Profiles.FirstOrDefault(profile => profile.Id == activeId)
            ?? snapshot.Profile
            ?? Profiles.FirstOrDefault();
        if (SelectedProfile is not null && !Profiles.Any(profile => profile.Id == SelectedProfile.Id))
        {
            Profiles.Add(SelectedProfile);
            RebuildProfileFilter();
        }
    }

    private void ReplaceProfiles(IEnumerable<SplitTunnelProfile> profiles)
    {
        var selectedId = SelectedProfile?.Id;
        Profiles.Clear();
        foreach (var profile in profiles.OrderBy(static profile => profile.Name, StringComparer.OrdinalIgnoreCase))
        {
            Profiles.Add(profile);
        }

        RebuildProfileFilter();
        if (selectedId is not null)
        {
            SelectedProfile = Profiles.FirstOrDefault(profile => profile.Id == selectedId) ?? SelectedProfile;
        }
    }

    private void RebuildProfileFilter()
    {
        FilteredProfiles.Clear();
        var search = ProfileSearchText.Trim();
        foreach (var profile in Profiles.Where(profile =>
                     string.IsNullOrEmpty(search)
                     || profile.Name.Contains(search, StringComparison.OrdinalIgnoreCase)
                     || profile.Description.Contains(search, StringComparison.OrdinalIgnoreCase)))
        {
            FilteredProfiles.Add(profile);
        }
    }

    public async Task SetEnabledAsync(bool enabled)
    {
        await RunAsync(async token =>
        {
            ApplyRuleUpdate(await _ipc.SendAsync<SplitTunnelUpdateResult>(
                IpcCommands.SetSplitTunnelingEnabled,
                new SplitTunnelEnabledRequest { Enabled = enabled },
                token).ConfigureAwait(true));
            await RefreshCoreAsync(token).ConfigureAwait(true);
        }).ConfigureAwait(true);
    }

    public async Task SetModeAsync(string? mode)
    {
        if (string.IsNullOrWhiteSpace(mode) || SelectedProfile is null)
        {
            return;
        }

        await RunAsync(async token =>
        {
            ApplyRuleUpdate(await _ipc.SendAsync<SplitTunnelUpdateResult>(
                IpcCommands.SetSplitTunnelMode,
                new SplitTunnelModeRequest { Mode = mode, ProfileId = SelectedProfile.Id },
                token).ConfigureAwait(true));
            await RefreshCoreAsync(token).ConfigureAwait(true);
        }).ConfigureAwait(true);
    }

    public async Task SelectProfileAsync(string? profileId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(profileId))
        {
            return;
        }

        if (IsBusy && cancellationToken == default)
        {
            return;
        }

        await RunAsync(async token =>
        {
            ApplyRuleUpdate(await _ipc.SendAsync<SplitTunnelUpdateResult>(
                IpcCommands.SetSplitTunnelProfile,
                new SplitTunnelProfileIdRequest { ProfileId = profileId },
                token).ConfigureAwait(true));
            await RefreshCoreAsync(token).ConfigureAwait(true);
        }).ConfigureAwait(true);
    }

    private async Task CreateProfileAsync()
    {
        if (string.IsNullOrWhiteSpace(NewProfileName))
        {
            return;
        }

        await RunAsync(async token =>
        {
            var created = await _ipc.SendAsync<SplitTunnelProfile>(
                IpcCommands.CreateSplitTunnelProfile,
                new SplitTunnelProfileNameRequest { Name = NewProfileName.Trim(), Mode = Mode },
                token).ConfigureAwait(true);
            NewProfileName = string.Empty;
            if (created is not null)
            {
                await _ipc.SendAsync<SplitTunnelUpdateResult>(
                    IpcCommands.SetSplitTunnelProfile,
                    new SplitTunnelProfileIdRequest { ProfileId = created.Id },
                    token).ConfigureAwait(true);
            }

            await RefreshCoreAsync(token).ConfigureAwait(true);
        }).ConfigureAwait(true);
    }

    private async Task CloneProfileAsync()
    {
        if (SelectedProfile is null)
        {
            return;
        }

        var sourceId = SelectedProfile.Id;
        var name = string.IsNullOrWhiteSpace(NewProfileName)
            ? SelectedProfile.Name + " copy"
            : NewProfileName.Trim();
        await RunAsync(async token =>
        {
            var cloned = await _ipc.SendAsync<SplitTunnelProfile>(
                IpcCommands.CloneSplitTunnelProfile,
                new SplitTunnelProfileCloneRequest { SourceId = sourceId, NewName = name },
                token).ConfigureAwait(true);
            NewProfileName = string.Empty;
            await RefreshCoreAsync(token).ConfigureAwait(true);
            if (cloned is not null)
            {
                SelectedProfile = Profiles.FirstOrDefault(profile => profile.Id == cloned.Id) ?? cloned;
            }
        }).ConfigureAwait(true);
    }

    public async Task SaveProfileAsync(SplitTunnelProfile profile)
    {
        await RunAsync(async token =>
        {
            ApplyRuleUpdate(await _ipc.SendAsync<SplitTunnelUpdateResult>(
                IpcCommands.UpdateSplitTunnelProfile,
                profile,
                token).ConfigureAwait(true));
            await RefreshCoreAsync(token).ConfigureAwait(true);
        }).ConfigureAwait(true);
    }

    public async Task SetIncludeKnownHelpersAsync(bool includeKnownHelpers)
    {
        if (SelectedProfile is null)
        {
            return;
        }

        var profile = SelectedProfile;
        await SaveProfileAsync(profile with
        {
            IncludeKnownHelpers = includeKnownHelpers,
            UpdatedAt = DateTimeOffset.UtcNow,
        }).ConfigureAwait(true);
    }

    private async Task SaveProfileAsync()
    {
        if (SelectedProfile is not null)
        {
            await SaveProfileAsync(SelectedProfile).ConfigureAwait(true);
        }
    }

    private async Task DeleteProfileAsync()
    {
        if (SelectedProfile is null)
        {
            return;
        }

        var id = SelectedProfile.Id;
        await RunAsync(async token =>
        {
            ApplyRuleUpdate(await _ipc.SendAsync<SplitTunnelUpdateResult>(
                IpcCommands.DeleteSplitTunnelProfile,
                new SplitTunnelProfileIdRequest { ProfileId = id },
                token).ConfigureAwait(true));
            await RefreshCoreAsync(token).ConfigureAwait(true);
        }).ConfigureAwait(true);
    }

    public async Task RenameProfileAsync(string name)
    {
        if (SelectedProfile is null || string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        await SaveProfileAsync(SelectedProfile with { Name = name.Trim(), UpdatedAt = DateTimeOffset.UtcNow }).ConfigureAwait(true);
        RenameProfileName = string.Empty;
    }

    private async Task AddApplicationAsync(ApplicationInfo? app)
    {
        if (app is null || SelectedProfile is null)
        {
            return;
        }

        var rule = FromApplicationInfo(app);
        await RunAsync(async token =>
        {
            ApplyRuleUpdate(await _ipc.SendAsync<SplitTunnelUpdateResult>(
                IpcCommands.AddAppRule,
                new AddAppRuleRequest { ProfileId = SelectedProfile.Id, App = IpcService.ToJson(rule) },
                token).ConfigureAwait(true));
            await RefreshCoreAsync(token).ConfigureAwait(true);
        }).ConfigureAwait(true);
    }

    private async Task AddManualAppAsync()
    {
        if (SelectedProfile is null || string.IsNullOrWhiteSpace(ManualExePath))
        {
            return;
        }

        var exePath = ManualExePath.Trim();
        await RunAsync(async token =>
        {
            ApplyRuleUpdate(await _ipc.SendAsync<SplitTunnelUpdateResult>(
                IpcCommands.AddManualApp,
                new AddManualAppRequest { ProfileId = SelectedProfile.Id, ExePath = exePath, DisplayName = null },
                token).ConfigureAwait(true));
            ManualExePath = string.Empty;
            await RefreshCoreAsync(token).ConfigureAwait(true);
        }).ConfigureAwait(true);
    }

    public async Task AddManualAppPathsAsync(IEnumerable<string>? paths)
    {
        if (SelectedProfile is null || paths is null)
        {
            return;
        }

        var exePaths = paths
            .Where(static path => !string.IsNullOrWhiteSpace(path))
            .Select(static path => path.Trim().Trim('"'))
            .Where(static path => path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            .Where(File.Exists)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (exePaths.Count == 0)
        {
            return;
        }

        await RunAsync(async token =>
        {
            SplitTunnelUpdateResult? update = null;
            foreach (var exePath in exePaths)
            {
                update = await _ipc.SendAsync<SplitTunnelUpdateResult>(
                    IpcCommands.AddManualApp,
                    new AddManualAppRequest { ProfileId = SelectedProfile.Id, ExePath = exePath, DisplayName = null },
                    token).ConfigureAwait(true);
            }

            ApplyRuleUpdate(update);
            await RefreshCoreAsync(token).ConfigureAwait(true);
        }).ConfigureAwait(true);
    }

    private async Task AddRuleAsync()
    {
        if (SelectedProfile is null || string.IsNullOrWhiteSpace(RuleValue))
        {
            return;
        }

        if (!Enum.TryParse<AppMatchType>(RuleMatchType, ignoreCase: true, out var matchType))
        {
            matchType = AppMatchType.ProcessName;
        }

        var value = matchType == AppMatchType.ProcessName && !RuleValue.Trim().EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? RuleValue.Trim() + ".exe"
            : RuleValue.Trim();
        var rule = new AppRule
        {
            MatchType = matchType,
            Value = value,
            DisplayName = string.IsNullOrWhiteSpace(RuleDisplayName) ? null : RuleDisplayName.Trim(),
            ExePath = matchType == AppMatchType.ProcessPath ? value : null,
            IconPath = matchType == AppMatchType.ProcessPath ? value : null,
            HelperProcesses = matchType == AppMatchType.ProcessName
                ? [AppMatch.ProcessName(value)]
                : [],
            IncludeKnownHelpers = true,
        };

        await RunAsync(async token =>
        {
            ApplyRuleUpdate(await _ipc.SendAsync<SplitTunnelUpdateResult>(
                IpcCommands.AddAppRule,
                new AddAppRuleRequest { ProfileId = SelectedProfile.Id, App = IpcService.ToJson(rule) },
                token).ConfigureAwait(true));
            RuleValue = string.Empty;
            RuleDisplayName = string.Empty;
            await RefreshCoreAsync(token).ConfigureAwait(true);
        }).ConfigureAwait(true);
    }

    private async Task RemoveRuleAsync(AppRule? rule)
    {
        if (SelectedProfile is null || rule is null)
        {
            return;
        }

        await RunAsync(async token =>
        {
            ApplyRuleUpdate(await _ipc.SendAsync<SplitTunnelUpdateResult>(
                IpcCommands.RemoveAppRule,
                new RemoveAppRuleRequest
                {
                    ProfileId = SelectedProfile.Id,
                    Value = rule.Value,
                    MatchType = rule.MatchType.ToString(),
                },
                token).ConfigureAwait(true));
            await RefreshCoreAsync(token).ConfigureAwait(true);
        }).ConfigureAwait(true);
    }

    public async Task UpdateRuleAsync(AppRule original, AppRule edited)
    {
        if (SelectedProfile is null)
        {
            return;
        }

        var profile = SelectedProfile;
        var apps = profile.Apps.ToList();
        var index = apps.FindIndex(candidate =>
            candidate.MatchType == original.MatchType
            && string.Equals(candidate.Value, original.Value, original.MatchType == AppMatchType.ProcessName ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal));
        if (index < 0)
        {
            return;
        }

        apps[index] = edited;
        await SaveProfileAsync(profile with { Apps = apps, UpdatedAt = DateTimeOffset.UtcNow }).ConfigureAwait(true);
    }

    public async Task AddDomainAsync(string? typeOverride)
    {
        if (SelectedProfile is null || string.IsNullOrWhiteSpace(DomainValue))
        {
            return;
        }

        var type = typeOverride ?? DomainType;
        await RunAsync(async token =>
        {
            ApplyRuleUpdate(await _ipc.SendAsync<SplitTunnelUpdateResult>(
                IpcCommands.AddDomainRule,
                new AddDomainRuleRequest { ProfileId = SelectedProfile.Id, Value = DomainValue.Trim(), Type = type },
                token).ConfigureAwait(true));
            DomainValue = string.Empty;
            await RefreshCoreAsync(token).ConfigureAwait(true);
        }).ConfigureAwait(true);
    }

    private async Task AddDomainEntryAsync()
    {
        await AddDomainAsync(DomainType).ConfigureAwait(true);
    }

    private async Task RemoveDomainAsync(DomainRule? domain)
    {
        if (SelectedProfile is null || domain is null)
        {
            return;
        }

        await RunAsync(async token =>
        {
            ApplyRuleUpdate(await _ipc.SendAsync<SplitTunnelUpdateResult>(
                IpcCommands.RemoveDomainRule,
                new RemoveDomainRuleRequest { ProfileId = SelectedProfile.Id, Value = domain.Value, Type = domain.Type.ToString() },
                token).ConfigureAwait(true));
            await RefreshCoreAsync(token).ConfigureAwait(true);
        }).ConfigureAwait(true);
    }

    private async Task AddIpAsync()
    {
        if (SelectedProfile is null || string.IsNullOrWhiteSpace(IpValue))
        {
            return;
        }

        await RunAsync(async token =>
        {
            ApplyRuleUpdate(await _ipc.SendAsync<SplitTunnelUpdateResult>(
                IpcCommands.AddIpRule,
                new AddIpRuleRequest { ProfileId = SelectedProfile.Id, Cidr = IpValue.Trim() },
                token).ConfigureAwait(true));
            IpValue = string.Empty;
            await RefreshCoreAsync(token).ConfigureAwait(true);
        }).ConfigureAwait(true);
    }

    private async Task RemoveIpAsync(string? cidr)
    {
        if (SelectedProfile is null || string.IsNullOrWhiteSpace(cidr))
        {
            return;
        }

        await RunAsync(async token =>
        {
            ApplyRuleUpdate(await _ipc.SendAsync<SplitTunnelUpdateResult>(
                IpcCommands.RemoveIpRule,
                new RemoveIpRuleRequest { ProfileId = SelectedProfile.Id, Cidr = cidr },
                token).ConfigureAwait(true));
            await RefreshCoreAsync(token).ConfigureAwait(true);
        }).ConfigureAwait(true);
    }

    private async Task SetLanBypassAsync(bool lanBypass)
    {
        if (SelectedProfile is null)
        {
            return;
        }

        await RunAsync(async token =>
        {
            ApplyRuleUpdate(await _ipc.SendAsync<SplitTunnelUpdateResult>(
                IpcCommands.SetLanBypass,
                new SetLanBypassRequest { ProfileId = SelectedProfile.Id, LanBypass = lanBypass },
                token).ConfigureAwait(true));
            await RefreshCoreAsync(token).ConfigureAwait(true);
        }).ConfigureAwait(true);
    }

    private async Task ReloadAsync()
    {
        await RunAsync(async token =>
        {
            ApplyRuleUpdate(await _ipc.SendAsync<SplitTunnelUpdateResult>(IpcCommands.ReloadSplitTunnel, cancellationToken: token).ConfigureAwait(true));
        }).ConfigureAwait(true);
    }

    public async Task RefreshAppsAsync()
    {
        var search = string.IsNullOrWhiteSpace(AppSearchText) ? null : AppSearchText.Trim();
        try
        {
            var payload = new ApplicationSearchRequest { Search = search };
            var runningTask = _ipc.SendAsync<List<ApplicationInfo>>(IpcCommands.ListRunningApps, payload, CreateAppToken()).ConfigureAwait(true);
            // ListRunningApps / ListInstalledApps работают параллельно, если уже не в общей операции.
            var running = await runningTask;
            RunningApplications.Clear();
            foreach (var app in running ?? [])
            {
                RunningApplications.Add(app);
            }

            RebuildApplicationFilter();
        }
        catch (OperationCanceledException)
        {
            // Поиск мог быть прерван новым вводом.
        }
        catch (Exception ex)
        {
            SetStatus(ServersError(ex), InfoBarSeverity.Error);
        }
    }

    public async Task RefreshInstalledAppsAsync(CancellationToken cancellationToken = default)
    {
        var payload = new ApplicationSearchRequest { Search = string.IsNullOrWhiteSpace(AppSearchText) ? null : AppSearchText.Trim() };
        var installed = await _ipc.SendAsync<List<ApplicationInfo>>(IpcCommands.ListInstalledApps, payload, cancellationToken).ConfigureAwait(true) ?? [];
        InstalledApplications.Clear();
        foreach (var app in installed)
        {
            InstalledApplications.Add(app);
        }

        RebuildApplicationFilter();
    }

    public async Task RefreshAllAppsAsync(CancellationToken cancellationToken = default)
    {
        var payload = new ApplicationSearchRequest { Search = string.IsNullOrWhiteSpace(AppSearchText) ? null : AppSearchText.Trim() };
        var runningTask = _ipc.SendAsync<List<ApplicationInfo>>(IpcCommands.ListRunningApps, payload, cancellationToken);
        var installedTask = _ipc.SendAsync<List<ApplicationInfo>>(IpcCommands.ListInstalledApps, payload, cancellationToken);
        await Task.WhenAll(runningTask, installedTask).ConfigureAwait(true);
        var running = await runningTask.ConfigureAwait(true) ?? [];
        var installed = await installedTask.ConfigureAwait(true) ?? [];
        RunningApplications.Clear();
        foreach (var app in running)
        {
            RunningApplications.Add(app);
        }

        InstalledApplications.Clear();
        foreach (var app in installed)
        {
            InstalledApplications.Add(app);
        }

        RebuildApplicationFilter();
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1822", Justification = "Keeps app-discovery cancellation policy explicit at call sites.")]
    private CancellationToken CreateAppToken()
    {
        // Отдельный токен поиска не отменяет операции профиля.
        return CancellationToken.None;
    }

    private void RebuildApplicationFilter()
    {
        FilteredApplications.Clear();
        var search = AppSearchText.Trim();
        IEnumerable<ApplicationInfo> source = AppDiscoveryFilter switch
        {
            RunningApps => RunningApplications.Where(static app => app.IsRunning),
            InstalledApps => InstalledApplications.Where(static app => app.IsInstalled || app.IsPackaged || app.ExePath is not null),
            PackagedApps => RunningApplications.Concat(InstalledApplications).Where(static app => app.IsPackaged).DistinctBy(static app => app.PackageFullName ?? app.PackageId ?? app.AppUserModelId ?? app.ProcessName, StringComparer.OrdinalIgnoreCase),
            _ => RunningApplications.Concat(InstalledApplications).DistinctBy(static app => app.ExePath ?? app.PackageFullName ?? app.AppUserModelId ?? app.ProcessName, StringComparer.OrdinalIgnoreCase),
        };

        foreach (var app in source.Where(app => MatchesSearch(app, search)).Take(500))
        {
            FilteredApplications.Add(app);
        }
    }

    private static bool MatchesSearch(ApplicationInfo app, string search)
    {
        return string.IsNullOrEmpty(search)
            || app.DisplayName.Contains(search, StringComparison.OrdinalIgnoreCase)
            || app.ProcessName.Contains(search, StringComparison.OrdinalIgnoreCase)
            || (app.ExePath?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false)
            || (app.Publisher?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false)
            || (app.PackageId?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false)
            || (app.PackageFamilyName?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false)
            || (app.PackageFullName?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false)
            || (app.AppUserModelId?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false);
    }

    public static AppRule FromApplicationInfo(ApplicationInfo app)
    {
        ArgumentNullException.ThrowIfNull(app);

        if (app.IsPackaged)
        {
            var packaged = AppRule.FromPackagedApp(
                app.DisplayName,
                app.PackageId ?? app.ProcessName,
                app.PackageFamilyName ?? string.Empty,
                app.PackageFullName ?? app.PackageId ?? app.ProcessName,
                app.InstallLocation,
                app.AppUserModelId);
            return packaged with
            {
                DisplayName = app.DisplayName,
                Publisher = app.Publisher,
                IconPath = app.IconPath,
                ExePath = app.ExePath,
            };
        }

        if (!string.IsNullOrWhiteSpace(app.ExePath))
        {
            return AppRule.FromExecutable(app.ExePath, app.DisplayName) with
            {
                Publisher = app.Publisher,
                IconPath = app.IconPath ?? app.ExePath,
            };
        }

        return AppRule.FromProcessName(app.ProcessName, app.DisplayName) with
        {
            Publisher = app.Publisher,
            IconPath = app.IconPath,
        };
    }

    private void ApplyRuleUpdate(SplitTunnelUpdateResult? update)
    {
        update ??= new SplitTunnelUpdateResult { Outcome = SplitTunnelUpdateOutcome.NotConnected };
        LastRuleUpdate = update;
        RuleUpdateMessage = update.Outcome switch
        {
            SplitTunnelUpdateOutcome.RuleSetOnlyNoRestart => _loc.T("RuleSetOnlyNoRestart"),
            SplitTunnelUpdateOutcome.RestartRequired => _loc.T("RestartRequired"),
            SplitTunnelUpdateOutcome.RestartedConnectionsReset => _loc.T("RestartedConnectionsReset"),
            SplitTunnelUpdateOutcome.NotConnected => _loc.T("NotConnected"),
            _ => _loc.T("OperationFailed"),
        } + (string.IsNullOrWhiteSpace(update.Reason) ? string.Empty : " " + IpcService.Sanitize(update.Reason));
        OnPropertyChanged(nameof(StructuralRestartWarning));
        OnPropertyChanged(nameof(NoDisconnectForRuleSet));
    }

    private async Task RunAsync(Func<CancellationToken, Task> operation)
    {
        if (IsBusy)
        {
            return;
        }

        _operationCts?.Cancel();
        _operationCts?.Dispose();
        _operationCts = new CancellationTokenSource();
        var token = _operationCts.Token;
        IsBusy = true;
        try
        {
            await operation(token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            SetStatus(_loc.T("OperationCanceled"), InfoBarSeverity.Warning);
        }
        catch (Exception ex)
        {
            SetStatus(ServersError(ex), InfoBarSeverity.Error);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private static string ServersError(Exception exception)
    {
        var message = exception is IpcException ipc ? ipc.Message : exception.Message;
        var sanitized = IpcService.Sanitize(message) ?? string.Empty;
        return sanitized.Length == 0 ? LocalizationService.Instance.T("OperationFailed") : sanitized;
    }

    private void Cancel()
    {
        _operationCts?.Cancel();
    }

    private void NotifyCommandsChanged()
    {
        RefreshCommand.NotifyCanExecuteChanged();
        RefreshAppsCommand.NotifyCanExecuteChanged();
        SetEnabledCommand.NotifyCanExecuteChanged();
        SetModeCommand.NotifyCanExecuteChanged();
        SelectProfileCommand.NotifyCanExecuteChanged();
        CreateProfileCommand.NotifyCanExecuteChanged();
        CloneProfileCommand.NotifyCanExecuteChanged();
        SaveProfileCommand.NotifyCanExecuteChanged();
        DeleteProfileCommand.NotifyCanExecuteChanged();
        AddApplicationCommand.NotifyCanExecuteChanged();
        AddManualAppCommand.NotifyCanExecuteChanged();
        AddManualAppPathsCommand.NotifyCanExecuteChanged();
        AddRuleCommand.NotifyCanExecuteChanged();
        RemoveRuleCommand.NotifyCanExecuteChanged();
        AddDomainCommand.NotifyCanExecuteChanged();
        RemoveDomainCommand.NotifyCanExecuteChanged();
        AddIpCommand.NotifyCanExecuteChanged();
        RemoveIpCommand.NotifyCanExecuteChanged();
        SetLanBypassCommand.NotifyCanExecuteChanged();
        ReloadCommand.NotifyCanExecuteChanged();
    }

    protected override void OnLanguageChanged()
    {
        if (LastRuleUpdate is not null)
        {
            ApplyRuleUpdate(LastRuleUpdate);
        }
    }

    public override async ValueTask DisposeAsync()
    {
        Cancel();
        _operationCts?.Dispose();
        _operationCts = null;
        await base.DisposeAsync().ConfigureAwait(false);
    }
}
