using System.ComponentModel;
using System.Windows;
using VpnClient.UI.Services;
using VpnClient.UI.ViewModels;
using NotifyIcon = Wpf.Ui.Tray.Controls.NotifyIcon;

namespace VpnClient.UI;

public partial class MainWindow : Window, IDisposable
{
    private readonly NotifyIcon _trayIcon = new();
    private readonly DashboardViewModel _dashboard;
    private readonly ServersViewModel _servers;
    private readonly ProgramsViewModel _programs;
    private readonly SourcesViewModel _sources;
    private readonly SettingsViewModel _settings;
    private readonly LogsViewModel _logs;
    private readonly TrayService _tray;
    private readonly SettingsService _settingsService;
    private bool _started;

    public MainWindow(
        DashboardViewModel dashboard,
        ServersViewModel servers,
        ProgramsViewModel programs,
        SourcesViewModel sources,
        SettingsViewModel settings,
        LogsViewModel logs,
        TrayService tray,
        SettingsService settingsService)
    {
        InitializeComponent();

        _dashboard = dashboard;
        _servers = servers;
        _programs = programs;
        _sources = sources;
        _settings = settings;
        _logs = logs;
        _tray = tray;
        _settingsService = settingsService;

        DashboardSection.DataContext = _dashboard;
        ServersSection.DataContext = _servers;
        ProgramsSection.DataContext = _programs;
        SourcesSection.DataContext = _sources;
        SettingsSection.DataContext = _settings;
        LogsSection.DataContext = _logs;
        DataContext = _dashboard;

        _dashboard.CrashReconnectRequested += (_, _) => ShowCrashReconnect();
        _dashboard.LogReceived += (_, line) => _logs.Add(line);
        _dashboard.ServersUpdated += (_, _) => { };
        _dashboard.SourceUpdated += async (_, _) =>
        {
            try
            {
                await _sources.RefreshAsync();
            }
            catch
            {
                // Ошибки отображаются в Sources.
            }
        };
        _dashboard.RulesUpdated += (_, _) => { };

        Loaded += OnLoaded;
        Closed += OnClosed;
    }

    private void SyncTitleBarTheme()
    {
        ThemeService.SyncTitleBar(this);
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_started)
        {
            return;
        }

        _started = true;
        SyncTitleBarTheme();
        _tray.Attach(_trayIcon, this, _dashboard, _servers, _programs);
        try
        {
            await _dashboard.StartAsync();
        }
        catch (Exception ex)
        {
            _dashboard.ApplyException(ex);
        }
    }

    private void ShowCrashReconnect()
    {
        // Не закрываем приложение; состояние можно восстановить из сервиса.
        _dashboard.SetStatusMessage(LocalizationService.Instance.T("CrashReconnect") + " " + _dashboard.StatusMessage);
    }

    private void OnWindowClosing(object? sender, CancelEventArgs e)
    {
        if (_tray.Quitting)
        {
            return;
        }

        if (_settingsService.Current.CloseToTray)
        {
            e.Cancel = true;
            _tray.CloseToTray();
        }
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _tray.Dispose();
    }

    public void Dispose()
    {
        _trayIcon.Dispose();
        GC.SuppressFinalize(this);
    }
}
