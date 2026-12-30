using System.Windows;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using VpnClient.UI.Services;
using VpnClient.UI.ViewModels;

namespace VpnClient.UI;

public partial class App : System.Windows.Application, IAsyncDisposable
{
    private ServiceProvider? _services;
    private SingleInstanceService? _singleInstance;

    public static IServiceProvider Services =>
        (System.Windows.Application.Current as App)?._services
        ?? throw new InvalidOperationException("Services are not initialized.");

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnDispatcherUnhandledException;

        try
        {
            _singleInstance = new SingleInstanceService();
            if (!_singleInstance.IsFirstInstance)
            {
                _singleInstance.SignalFirstInstance();
                Shutdown();
                return;
            }

            var services = new ServiceCollection();
            ConfigureServices(services);
            _services = services.BuildServiceProvider();

            var settings = _services.GetRequiredService<SettingsService>();
            await settings.LoadAsync().ConfigureAwait(true);

            LocalizationService.Instance.SetLanguage(settings.Current.Language);
            _services.GetRequiredService<ThemeService>().Apply(settings.Current.Theme);

            _singleInstance.RegisterRestore(() =>
            {
                Dispatcher.Invoke(() => _services?.GetService<TrayService>()?.RestoreWindow());
            });

            var window = _services.GetRequiredService<MainWindow>();
            MainWindow = window;
            window.Show();

            if (e.Args.Any(static arg => string.Equals(arg, WindowsAutostartService.MinimizedArgument, StringComparison.OrdinalIgnoreCase)))
            {
                _services.GetRequiredService<TrayService>().CloseToTray();
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                IpcService.Sanitize(ex.Message) ?? ex.GetType().Name,
                LocalizationService.Instance.T("AppTitle"),
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        var exceptionType = e.Exception.GetType().Name;
        var safeMessage = IpcService.Sanitize(e.Exception.Message) ?? exceptionType;
        var localization = LocalizationService.Instance;
        var display = localization.T("CrashReconnect") + " [" + exceptionType + "] " + safeMessage;

        try
        {
            _services?.GetService<DashboardViewModel>()?.SetStatusMessage(display);
            _services?.GetService<LogsViewModel>()?.Add(display);
        }
        catch
        {
            // Error reporting must not trigger recursive failures.
        }

        try
        {
            MessageBox.Show(
                display,
                localization.T("AppTitle"),
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
        catch
        {
            // If UI rendering itself failed, still mark the dispatcher exception handled after reporting attempts.
        }

        // Keep the app alive; Dashboard/CrashReconnect + logs + service polling can restore state.
        e.Handled = true;
    }

    private static void ConfigureServices(IServiceCollection services)
    {
        services.AddSingleton<SettingsService>();
        services.AddSingleton<ThemeService>();
        services.AddSingleton<TrayService>();
        services.AddSingleton<IAutostartService, WindowsAutostartService>();
        services.AddSingleton<IpcService>();
        services.AddSingleton<IIpcService>(static provider => provider.GetRequiredService<IpcService>());
        services.AddSingleton<QrCodeService>();
        services.AddSingleton<AppIconService>();
        services.AddSingleton<IUpdateChecker, UpdateChecker>();

        services.AddSingleton<ServersViewModel>();
        services.AddSingleton<ProgramsViewModel>();
        services.AddSingleton<LogsViewModel>();
        services.AddSingleton<SourcesViewModel>();
        services.AddSingleton<DashboardViewModel>();
        services.AddSingleton<SettingsViewModel>();

        services.AddSingleton<MainWindow>();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
            DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine("VpnClient UI shutdown failed: " + ex.GetType().Name);
        }

        base.OnExit(e);
    }

    public async ValueTask DisposeAsync()
    {
        var services = _services;
        _services = null;
        if (services is not null)
        {
            await services.DisposeAsync().ConfigureAwait(false);
        }

        _singleInstance?.Dispose();
        _singleInstance = null;
        GC.SuppressFinalize(this);
    }
}
