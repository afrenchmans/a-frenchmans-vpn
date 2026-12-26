using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using Microsoft.Win32;
using VpnClient.UI.Services;
using VpnClient.UI.ViewModels;
using Wpf.Ui.Controls;

namespace VpnClient.UI.Views;

public partial class SettingsView : System.Windows.Controls.UserControl
{
    public SettingsView()
    {
        InitializeComponent();
        Loaded += async (_, _) =>
        {
            if (DataContext is SettingsViewModel vm)
            {
                await vm.InitializeAsync();
            }
        };
    }

    private void OnOpenRepositoryClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is SettingsViewModel vm)
        {
            OpenExternal(vm.RepositoryUrl, vm);
        }
    }

    private void OnOpenReleasesClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is SettingsViewModel vm)
        {
            OpenExternal(vm.ReleasesUrl, vm);
        }
    }

    private static void OpenExternal(string url, SettingsViewModel vm)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or PlatformNotSupportedException)
        {
            vm.SetStatus(IpcService.Sanitize(ex.Message) ?? vm.StatusMessage, InfoBarSeverity.Error);
        }
    }

    private async void OnExportSanitizedLogsClick(object sender, RoutedEventArgs e)
    {
        if (App.Services.GetService(typeof(LogsViewModel)) is not LogsViewModel logs)
        {
            return;
        }

        await logs.RefreshAsync();
        var loc = LocalizationService.Instance;
        var dialog = new SaveFileDialog
        {
            Filter = loc.T("ExportLogsFilter"),
            FileName = $"vpnclient-sanitized-{DateTimeOffset.Now:yyyyMMdd-HHmmss}.log",
            Title = loc.T("ExportLogs"),
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true)
        {
            try
            {
                await logs.ExportAsync(dialog.FileName);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                System.Windows.MessageBox.Show(Window.GetWindow(this), IpcService.Sanitize(ex.Message) ?? loc.T("OperationFailed"), loc.T("AppTitle"), System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
            }
        }
    }
}
