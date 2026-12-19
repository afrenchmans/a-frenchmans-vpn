using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using VpnClient.Contracts;
using VpnClient.UI.Services;
using VpnClient.UI.ViewModels;

namespace VpnClient.UI.Views;

public partial class ServersView : System.Windows.Controls.UserControl
{
    public ServersView()
    {
        InitializeComponent();
        Loaded += async (_, _) =>
        {
            if (DataContext is ServersViewModel vm)
            {
                await vm.RefreshAsync();
            }
        };
    }

    private void OnServerDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is ServersViewModel vm
            && sender is ListViewItem { DataContext: ServerItemViewModel server })
        {
            vm.ActivateServer(server);
            e.Handled = true;
        }
    }

    private async void OnImportQrFileClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not ServersViewModel vm)
        {
            return;
        }

        var loc = LocalizationService.Instance;
        var dialog = new OpenFileDialog
        {
            Filter = loc.T("ImportQrFileFilter"),
            CheckFileExists = true,
            Multiselect = false,
            Title = loc.T("ImportQrFile"),
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true)
        {
            await vm.ImportQrFileAsync(dialog.FileName);
        }
    }

    private async void OnAddCustomSourceClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not ServersViewModel vm || string.IsNullOrWhiteSpace(vm.ManualServerText))
        {
            return;
        }

        var value = vm.ManualServerText.Trim();
        if (Uri.TryCreate(value, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
        {
            try
            {
                // Custom source из Servers: URL подписки. WireGuard/share-links остаются manual server.
                // Используем тот же IPC AddSource через SourcesViewModel? Здесь отправляем напрямую.
                var ipc = App.Services.GetService(typeof(IpcService)) as IpcService;
                if (ipc is not null)
                {
                    await ipc.SendAsync(IpcCommands.AddSource, new AddSourceRequest { Url = value }, CancellationToken.None);
                    vm.ManualServerText = string.Empty;
                    await vm.RefreshAsync();
                }
            }
            catch (Exception ex)
            {
                vm.ManualServerText = value;
                // StatusMessage санитизируется VM.
                vm.StatusMessage = IpcService.Sanitize(ex.Message) ?? string.Empty;
            }
        }
        else
        {
            await vm.ImportContentAsync(value, addAsSourceIfUrl: false);
            vm.ManualServerText = string.Empty;
        }
    }
}
