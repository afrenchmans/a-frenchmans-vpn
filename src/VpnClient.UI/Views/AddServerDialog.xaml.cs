using System.Windows;
using Microsoft.Win32;
using VpnClient.UI.Services;
using VpnClient.UI.ViewModels;

namespace VpnClient.UI.Views;

public partial class AddServerDialog : Window
{
    public AddServerDialog()
    {
        InitializeComponent();
    }

    private ServersViewModel? ViewModel => DataContext as ServersViewModel;

    private async void OnAddClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } vm || string.IsNullOrWhiteSpace(vm.ManualServerText))
        {
            return;
        }

        await vm.ImportContentAsync(vm.ManualServerText, addAsSourceIfUrl: true);
        if (!vm.LastOperationFailed)
        {
            vm.ManualServerText = string.Empty;
            Close();
        }
    }

    private async void OnImportClipboardClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } vm || !HasClipboardText())
        {
            return;
        }

        await vm.ImportClipboardAsync();
        if (!vm.LastOperationFailed)
        {
            Close();
        }
    }

    private static bool HasClipboardText()
    {
        try
        {
            return System.Windows.Clipboard.ContainsText()
                && !string.IsNullOrWhiteSpace(System.Windows.Clipboard.GetText());
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            return false;
        }
    }

    private async void OnImportQrClipboardClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } vm)
        {
            return;
        }

        await vm.ImportQrClipboardAsync();
        if (!vm.LastOperationFailed)
        {
            Close();
        }
    }

    private async void OnImportQrFileClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } vm)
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
        if (dialog.ShowDialog(Window.GetWindow(this) ?? this) == true)
        {
            await vm.ImportQrFileAsync(dialog.FileName);
            if (!vm.LastOperationFailed)
            {
                Close();
            }
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e)
    {
        Close();
    }
}
