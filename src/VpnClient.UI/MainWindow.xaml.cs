using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using VpnClient.UI.Services;
using VpnClient.UI.ViewModels;
using VpnClient.UI.Views;
using Wpf.Ui.Controls;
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
    private readonly Dictionary<AppSection, FrameworkElement> _pages;
    private readonly Dictionary<AppSection, NavigationViewItem> _navItems;
    private AppSection _currentSection = AppSection.Dashboard;
    private bool _contentShown;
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

        _pages = new Dictionary<AppSection, FrameworkElement>
        {
            [AppSection.Dashboard] = new DashboardView { DataContext = _dashboard },
            [AppSection.Servers] = new ServersView { DataContext = _servers },
            [AppSection.Programs] = new ProgramsView { DataContext = _programs },
            [AppSection.Sources] = new SourcesView { DataContext = _sources },
            [AppSection.Settings] = new SettingsView { DataContext = _settings },
            [AppSection.Logs] = new LogsView { DataContext = _logs },
        };
        _navItems = new Dictionary<AppSection, NavigationViewItem>
        {
            [AppSection.Dashboard] = NavDashboard,
            [AppSection.Servers] = NavServers,
            [AppSection.Programs] = NavPrograms,
            [AppSection.Sources] = NavSources,
            [AppSection.Settings] = NavSettings,
            [AppSection.Logs] = NavLogs,
        };
        DataContext = _dashboard;

        _dashboard.LogReceived += (_, line) => _logs.Add(line);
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
        _dashboard.NavigationRequested += (_, section) => Dispatcher.Invoke(() => NavigateTo(section));
        _programs.PropertyChanged += OnProgramsPropertyChanged;

        Loaded += OnLoaded;
        Closed += OnClosed;
    }

    private void OnProgramsPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ProgramsViewModel.SelectedProfile)
            or nameof(ProgramsViewModel.IsEnabled)
            or nameof(ProgramsViewModel.Mode)
            or nameof(ProgramsViewModel.SelectedProfileName))
        {
            _dashboard.NotifyProfileChanged();
        }
    }

    private void OnNavItemClick(object sender, RoutedEventArgs e)
    {
        if (sender is NavigationViewItem { Tag: string tag } && Enum.TryParse<AppSection>(tag, out var section))
        {
            NavigateTo(section);
        }
    }

    private void NavigateTo(AppSection section, bool force = false)
    {
        if (!force && _contentShown && section == _currentSection)
        {
            return;
        }

        _currentSection = section;
        foreach (var (key, item) in _navItems)
        {
            if (key == section)
            {
                item.Activate(Navigation);
            }
            else
            {
                item.Deactivate(Navigation);
            }
        }

        if (!_pages.TryGetValue(section, out var page))
        {
            return;
        }

        Navigation.ReplaceContent(page, page.DataContext);
        _contentShown = true;
        if (section == AppSection.Dashboard)
        {
            _dashboard.NotifyProfileChanged();
        }
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (Keyboard.Modifiers == ModifierKeys.Control)
        {
            AppSection? target = key switch
            {
                Key.D1 or Key.NumPad1 => AppSection.Dashboard,
                Key.D2 or Key.NumPad2 => AppSection.Servers,
                Key.D3 or Key.NumPad3 => AppSection.Programs,
                Key.D4 or Key.NumPad4 => AppSection.Sources,
                Key.D5 or Key.NumPad5 => AppSection.Settings,
                Key.D6 or Key.NumPad6 => AppSection.Logs,
                _ => null,
            };
            if (target is not null)
            {
                NavigateTo(target.Value);
                e.Handled = true;
                return;
            }
        }

        if (key == Key.Enter
            && _currentSection == AppSection.Dashboard
            && !IsInteractiveElementFocused()
            && _dashboard.ConnectCommand.CanExecute(null))
        {
            _dashboard.ConnectCommand.Execute(null);
            e.Handled = true;
        }
    }

    private static bool IsInteractiveElementFocused()
    {
        if (Keyboard.FocusedElement is not DependencyObject focused)
        {
            return false;
        }

        for (var current = focused; current is not null;)
        {
            if (current is TextBoxBase or Selector or ButtonBase)
            {
                return true;
            }

            current = VisualTreeHelper.GetParent(current) ?? LogicalTreeHelper.GetParent(current) as DependencyObject;
        }

        return false;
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
        NavigateTo(_currentSection, force: true);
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
        _programs.PropertyChanged -= OnProgramsPropertyChanged;
        _tray.Dispose();
    }

    public void Dispose()
    {
        _trayIcon.Dispose();
        GC.SuppressFinalize(this);
    }
}
