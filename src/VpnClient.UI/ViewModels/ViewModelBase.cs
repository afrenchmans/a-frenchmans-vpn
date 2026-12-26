using CommunityToolkit.Mvvm.ComponentModel;
using VpnClient.UI.Services;
using Wpf.Ui.Controls;

namespace VpnClient.UI.ViewModels;

/// <summary>
/// Базовый класс ViewModel: статусная плашка (InfoBar) с уровнем важности и
/// автоматическое обновление локализованных свойств при смене языка.
/// </summary>
public abstract class ViewModelBase : ObservableObject, IAsyncDisposable
{
    private readonly LocalizationService _loc = LocalizationService.Instance;
    private string _statusMessage = string.Empty;
    private InfoBarSeverity _statusSeverity = InfoBarSeverity.Informational;
    private bool _isStatusOpen;

    protected ViewModelBase()
    {
        _loc.LanguageChanged += OnLocalizationChanged;
    }

    public string StatusMessage
    {
        get => _statusMessage;
        set => ApplyStatusMessage(value, _statusSeverity);
    }

    public InfoBarSeverity StatusSeverity
    {
        get => _statusSeverity;
        private set
        {
            if (SetProperty(ref _statusSeverity, value))
            {
                OnPropertyChanged(nameof(StatusTitle));
            }
        }
    }

    public bool IsStatusOpen
    {
        get => _isStatusOpen;
        set => SetProperty(ref _isStatusOpen, value);
    }

    public string StatusTitle => _loc.T(_statusSeverity switch
    {
        InfoBarSeverity.Success => "StatusSuccess",
        InfoBarSeverity.Warning => "StatusWarning",
        InfoBarSeverity.Error => "StatusError",
        _ => "StatusInfo",
    });

    protected LocalizationService Loc => _loc;

    public void SetStatus(string? message, InfoBarSeverity severity = InfoBarSeverity.Informational)
    {
        var sanitized = IpcService.Sanitize(message) ?? string.Empty;
        if (sanitized.Length == 0)
        {
            ClearStatus();
            return;
        }

        StatusSeverity = severity;
        ApplyStatusMessage(sanitized, severity);
    }

    public void ClearStatus()
    {
        StatusSeverity = InfoBarSeverity.Informational;
        ApplyStatusMessage(string.Empty, InfoBarSeverity.Informational);
    }

    private void ApplyStatusMessage(string? value, InfoBarSeverity severity)
    {
        var sanitized = IpcService.Sanitize(value) ?? string.Empty;
        if (sanitized.Length == 0)
        {
            SetProperty(ref _statusMessage, string.Empty, nameof(StatusMessage));
            StatusSeverity = InfoBarSeverity.Informational;
            IsStatusOpen = false;
            return;
        }

        StatusSeverity = severity;
        SetProperty(ref _statusMessage, sanitized, nameof(StatusMessage));
        IsStatusOpen = true;
    }

    private void OnLocalizationChanged(object? sender, EventArgs e)
    {
        OnPropertyChanged(string.Empty);
        OnLanguageChanged();
    }

    /// <summary>Вызывается после смены языка; переопределяйте для пересборки локализованных коллекций.</summary>
    protected virtual void OnLanguageChanged()
    {
    }

    public virtual ValueTask DisposeAsync()
    {
        _loc.LanguageChanged -= OnLocalizationChanged;
        GC.SuppressFinalize(this);
        return ValueTask.CompletedTask;
    }
}
