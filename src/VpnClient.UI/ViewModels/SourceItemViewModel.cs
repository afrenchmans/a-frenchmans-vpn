using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using VpnClient.Contracts;
using VpnClient.UI.Services;

namespace VpnClient.UI.ViewModels;

/// <summary>
/// Строка списка источников: хранит последний SourceSummary и локальное состояние
/// обновления/ошибки конкретной строки.
/// </summary>
public sealed class SourceItemViewModel : ObservableObject
{
    private readonly LocalizationService _loc = LocalizationService.Instance;
    private SourceSummary _summary;
    private bool _isRefreshing;
    private string _operationError = string.Empty;

    public SourceItemViewModel(SourceSummary summary)
    {
        _summary = summary;
    }

    public SourceSummary Summary => _summary;

    public string Id => _summary.Id;

    public string Name => _summary.Name;

    public string Url => _summary.Url;

    public bool Enabled => _summary.Enabled;

    public bool AutoUpdate => _summary.AutoUpdate;

    public DateTimeOffset? LastFetchAt => _summary.LastFetchAt;

    public DateTimeOffset? LastSuccessAt => _summary.LastSuccessAt;

    public string? LastError => OperationError.Length > 0 ? OperationError : _summary.LastError;

    public string OperationError => _operationError;

    public bool IsRefreshing
    {
        get => _isRefreshing;
        set
        {
            if (SetProperty(ref _isRefreshing, value))
            {
                RaiseStateChanged();
            }
        }
    }

    public bool HasError => !string.IsNullOrWhiteSpace(LastError);

    public bool IsOk => !IsRefreshing && !HasError && LastSuccessAt is not null;

    public string StateText
    {
        get
        {
            if (IsRefreshing)
            {
                return _loc.T("Refreshing");
            }

            if (HasError)
            {
                return _loc.T("SourceError");
            }

            return LastSuccessAt is not null ? _loc.T("SourceOk") : _loc.T("SourceNeverFetched");
        }
    }

    public string StateDetails => HasError
        ? IpcService.Sanitize(LastError) ?? _loc.T("SourceError")
        : StateText;

    public string LastFetchDisplay => LastFetchAt is null
        ? "—"
        : LastFetchAt.Value.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);

    public string LastSuccessDisplay => LastSuccessAt is null
        ? "—"
        : LastSuccessAt.Value.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);

    public string LastErrorDisplay => string.IsNullOrWhiteSpace(LastError)
        ? "—"
        : IpcService.Sanitize(LastError) ?? "—";

    public void Update(SourceSummary summary)
    {
        ArgumentNullException.ThrowIfNull(summary);
        _summary = summary;
        OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(Id));
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(Url));
        OnPropertyChanged(nameof(Enabled));
        OnPropertyChanged(nameof(AutoUpdate));
        OnPropertyChanged(nameof(LastFetchAt));
        OnPropertyChanged(nameof(LastSuccessAt));
        OnPropertyChanged(nameof(LastFetchDisplay));
        OnPropertyChanged(nameof(LastSuccessDisplay));
        RaiseStateChanged();
    }

    public void SetOperationError(string? message)
    {
        _operationError = IpcService.Sanitize(message) ?? string.Empty;
        OnPropertyChanged(nameof(OperationError));
        RaiseStateChanged();
    }

    public void ClearOperationError()
    {
        if (_operationError.Length == 0)
        {
            return;
        }

        _operationError = string.Empty;
        OnPropertyChanged(nameof(OperationError));
        RaiseStateChanged();
    }

    public void RaiseLocalizationChanged()
    {
        RaiseStateChanged();
    }

    private void RaiseStateChanged()
    {
        OnPropertyChanged(nameof(LastError));
        OnPropertyChanged(nameof(HasError));
        OnPropertyChanged(nameof(IsOk));
        OnPropertyChanged(nameof(StateText));
        OnPropertyChanged(nameof(StateDetails));
        OnPropertyChanged(nameof(LastErrorDisplay));
    }
}
