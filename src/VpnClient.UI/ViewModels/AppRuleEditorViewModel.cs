using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using VpnClient.Core.SplitTunneling;

namespace VpnClient.UI.ViewModels;

public sealed class HelperProcessViewModel : ObservableObject
{
    private string _matchType = nameof(AppMatchType.ProcessName);
    private string _value = string.Empty;

    public string MatchType
    {
        get => _matchType;
        set => SetProperty(ref _matchType, value);
    }

    public string Value
    {
        get => _value;
        set => SetProperty(ref _value, value);
    }

    public static HelperProcessViewModel FromMatch(AppMatch match) => new() { MatchType = match.Type.ToString(), Value = match.Value };

    public AppMatch ToMatch()
    {
        if (!Enum.TryParse<AppMatchType>(MatchType, ignoreCase: true, out var type))
        {
            type = AppMatchType.ProcessName;
        }

        return new AppMatch { Type = type, Value = Value.Trim() };
    }
}

public sealed class AppRuleEditorViewModel : ObservableObject
{
    private string _matchType = nameof(AppMatchType.ProcessName);
    private string _value = string.Empty;
    private string _displayName = string.Empty;
    private string _publisher = string.Empty;
    private string _exePath = string.Empty;
    private string _packageId = string.Empty;
    private string _packageFamilyName = string.Empty;
    private string _packageFullName = string.Empty;
    private string _appUserModelId = string.Empty;
    private bool _includeKnownHelpers = true;
    private bool _isPackaged;

    public ObservableCollection<HelperProcessViewModel> Helpers { get; } = [];

    public IReadOnlyList<string> MatchTypes { get; } =
    [
        nameof(AppMatchType.ProcessName),
        nameof(AppMatchType.ProcessPath),
        nameof(AppMatchType.ProcessPathRegex),
    ];

    public string MatchType
    {
        get => _matchType;
        set => SetProperty(ref _matchType, value);
    }

    public string Value
    {
        get => _value;
        set => SetProperty(ref _value, value);
    }

    public string DisplayName
    {
        get => _displayName;
        set => SetProperty(ref _displayName, value);
    }

    public string Publisher
    {
        get => _publisher;
        set => SetProperty(ref _publisher, value);
    }

    public string ExePath
    {
        get => _exePath;
        set => SetProperty(ref _exePath, value);
    }

    public string PackageId
    {
        get => _packageId;
        set => SetProperty(ref _packageId, value);
    }

    public string PackageFamilyName
    {
        get => _packageFamilyName;
        set => SetProperty(ref _packageFamilyName, value);
    }

    public string PackageFullName
    {
        get => _packageFullName;
        set => SetProperty(ref _packageFullName, value);
    }

    public string AppUserModelId
    {
        get => _appUserModelId;
        set => SetProperty(ref _appUserModelId, value);
    }

    public bool IncludeKnownHelpers
    {
        get => _includeKnownHelpers;
        set => SetProperty(ref _includeKnownHelpers, value);
    }

    public bool IsPackaged
    {
        get => _isPackaged;
        set => SetProperty(ref _isPackaged, value);
    }

    public static AppRuleEditorViewModel FromRule(AppRule rule)
    {
        var vm = new AppRuleEditorViewModel
        {
            MatchType = rule.MatchType.ToString(),
            Value = rule.Value,
            DisplayName = rule.DisplayName ?? string.Empty,
            Publisher = rule.Publisher ?? string.Empty,
            ExePath = rule.ExePath ?? string.Empty,
            PackageId = rule.PackageId ?? string.Empty,
            PackageFamilyName = rule.PackageFamilyName ?? string.Empty,
            PackageFullName = rule.PackageFullName ?? string.Empty,
            AppUserModelId = rule.AppUserModelId ?? string.Empty,
            IncludeKnownHelpers = rule.IncludeKnownHelpers,
            IsPackaged = rule.IsPackaged,
        };
        foreach (var helper in rule.HelperProcesses)
        {
            vm.Helpers.Add(HelperProcessViewModel.FromMatch(helper));
        }

        return vm;
    }

    public AppRule ApplyTo(AppRule original)
    {
        if (!Enum.TryParse<AppMatchType>(MatchType, ignoreCase: true, out var matchType))
        {
            matchType = AppMatchType.ProcessName;
        }

        return original with
        {
            MatchType = matchType,
            Value = Value.Trim(),
            DisplayName = NullIfEmpty(DisplayName),
            Publisher = NullIfEmpty(Publisher),
            ExePath = NullIfEmpty(ExePath),
            PackageId = NullIfEmpty(PackageId),
            PackageFamilyName = NullIfEmpty(PackageFamilyName),
            PackageFullName = NullIfEmpty(PackageFullName),
            AppUserModelId = NullIfEmpty(AppUserModelId),
            IncludeKnownHelpers = IncludeKnownHelpers,
            IsPackaged = IsPackaged,
            HelperProcesses = Helpers
                .Where(static helper => !string.IsNullOrWhiteSpace(helper.Value))
                .Select(static helper => helper.ToMatch())
                .ToList(),
        };
    }

    private static string? NullIfEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
