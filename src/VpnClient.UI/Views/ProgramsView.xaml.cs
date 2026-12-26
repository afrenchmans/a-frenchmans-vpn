using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using VpnClient.Core.SplitTunneling;
using VpnClient.UI.Services;
using VpnClient.UI.ViewModels;

namespace VpnClient.UI.Views;

public partial class ProgramsView : System.Windows.Controls.UserControl
{
    public ProgramsView()
    {
        InitializeComponent();
        Loaded += async (_, _) =>
        {
            if (DataContext is ProgramsViewModel vm)
            {
                try
                {
                    await vm.RefreshAsync();
                    await vm.RefreshAllAppsAsync();
                }
                catch
                {
                    // Ошибки показываются в VM; UI не падает.
                }
            }
        };
    }

    private ProgramsViewModel? Vm => DataContext as ProgramsViewModel;

    private void OnSplitEnabledClick(object sender, RoutedEventArgs e)
    {
        if (Vm is null || sender is not CheckBox checkBox)
        {
            return;
        }

        _ = Vm.SetEnabledAsync(checkBox.IsChecked == true);
    }

    private void OnProfileSelected(object sender, SelectionChangedEventArgs e)
    {
        if (Vm is null || e.AddedItems.Count == 0 || e.AddedItems[0] is not SplitTunnelProfile profile)
        {
            return;
        }

        // Если RefreshCoreAsync только что синхронизировал список, повторный SetSplitTunnelProfile безвреден.
        if (Vm.SelectedProfile?.Id == profile.Id)
        {
            return;
        }

        _ = Vm.SelectProfileAsync(profile.Id);
    }

    private void OnRenameProfileClick(object sender, RoutedEventArgs e)
    {
        if (Vm is not null && !string.IsNullOrWhiteSpace(Vm.RenameProfileName))
        {
            _ = Vm.RenameProfileAsync(Vm.RenameProfileName);
        }
    }

    private void OnApplyModeClick(object sender, RoutedEventArgs e)
    {
        if (Vm is not null)
        {
            _ = Vm.SetModeAsync(Vm.Mode);
        }
    }

    private void OnLanBypassClick(object sender, RoutedEventArgs e)
    {
        if (Vm is null)
        {
            return;
        }

        var enabled = sender is CheckBox checkBox ? checkBox.IsChecked == true : !Vm.LanBypass;
        _ = Vm.SetLanBypassCommand.ExecuteAsync(enabled);
    }

    private async void OnIncludeKnownHelpersClick(object sender, RoutedEventArgs e)
    {
        if (Vm is null || sender is not CheckBox checkBox)
        {
            return;
        }

        await Vm.SetIncludeKnownHelpersAsync(checkBox.IsChecked == true);
    }

    private async void OnAddSelectedAppClick(object sender, RoutedEventArgs e)
    {
        if (Vm is null || AppsList.SelectedItem is not Models.ApplicationInfo app)
        {
            return;
        }

        await Vm.AddApplicationCommand.ExecuteAsync(app);
    }

    private void OnRemoveRuleClick(object sender, RoutedEventArgs e)
    {
        if (Vm is not null && ProfileAppsList.SelectedItem is AppRule rule)
        {
            _ = Vm.RemoveRuleCommand.ExecuteAsync(rule);
        }
    }

    private async void OnEditRuleClick(object sender, RoutedEventArgs e)
    {
        if (Vm is null || ProfileAppsList.SelectedItem is not AppRule rule)
        {
            return;
        }

        var dialog = new AppRuleEditorDialog(rule) { Owner = Window.GetWindow(this) };
        if (dialog.ShowDialog() == true && dialog.ResultRule is { } edited)
        {
            await Vm.UpdateRuleAsync(rule, edited);
        }
    }

    private void OnRemoveDomainClick(object sender, RoutedEventArgs e)
    {
        if (Vm is not null && DomainsList.SelectedItem is DomainRule domain)
        {
            _ = Vm.RemoveDomainCommand.ExecuteAsync(domain);
        }
    }

    private void OnRemoveIpClick(object sender, RoutedEventArgs e)
    {
        if (Vm is not null && IpList.SelectedItem is string cidr)
        {
            _ = Vm.RemoveIpCommand.ExecuteAsync(cidr);
        }
    }

    private void OnChooseExeClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Filter = "Executable (*.exe)|*.exe",
            CheckFileExists = true,
            Multiselect = true,
            Title = LocalizationService.Instance.T("ManualAdd"),
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true)
        {
            if (Vm is not null)
            {
                _ = Vm.AddManualAppPathsAsync(dialog.FileNames);
            }
        }
    }

    private void OnDragOver(object sender, System.Windows.DragEventArgs e)
    {
        e.Effects = ContainsExeDrop(e.Data) ? System.Windows.DragDropEffects.Copy : System.Windows.DragDropEffects.None;
        e.Handled = true;
    }

    private void OnDropExe(object sender, System.Windows.DragEventArgs e)
    {
        if (Vm is null)
        {
            return;
        }

        if (e.Data.GetData(System.Windows.DataFormats.FileDrop) is string[] files)
        {
            var exeFiles = files.Where(static file => file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)).ToList();
            if (exeFiles.Count > 0)
            {
                _ = Vm.AddManualAppPathsAsync(exeFiles);
            }
        }
    }

    private static bool ContainsExeDrop(System.Windows.IDataObject data)
    {
        if (!data.GetDataPresent(System.Windows.DataFormats.FileDrop))
        {
            return false;
        }

        return data.GetData(System.Windows.DataFormats.FileDrop) is string[] files
            && files.Any(static file => file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase));
    }
}
