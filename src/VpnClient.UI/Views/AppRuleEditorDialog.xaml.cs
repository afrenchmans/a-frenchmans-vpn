using System.Windows;
using System.Windows.Controls;
using VpnClient.Core.SplitTunneling;
using VpnClient.UI.Services;
using VpnClient.UI.ViewModels;

namespace VpnClient.UI.Views;

public partial class AppRuleEditorDialog : Window
{
    public AppRuleEditorDialog(AppRule rule)
    {
        InitializeComponent();
        ViewModel = AppRuleEditorViewModel.FromRule(rule);
        Original = rule;
        DataContext = ViewModel;

        // MatchTypeBox.ItemsSource задаётся из VM; типы helper — локальные значения enum.
        AddHelperButton.Click += OnAddHelper;
        RemoveHelperButton.Click += OnRemoveHelper;
        SaveButton.Click += OnSave;
    }

    public AppRule Original { get; }

    public AppRuleEditorViewModel ViewModel { get; }

    public AppRule? ResultRule { get; private set; }

    private void OnAddHelper(object sender, RoutedEventArgs e)
    {
        var type = (HelperMatchTypeBox.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? nameof(AppMatchType.ProcessName);
        var value = HelperValueBox.Text.Trim();
        if (value.Length == 0)
        {
            return;
        }

        ViewModel.Helpers.Add(new HelperProcessViewModel { MatchType = type, Value = value });
        HelperValueBox.Clear();
    }

    private void OnRemoveHelper(object sender, RoutedEventArgs e)
    {
        if (HelpersList.SelectedItem is HelperProcessViewModel helper)
        {
            _ = ViewModel.Helpers.Remove(helper);
        }
    }

    private void OnSave(object sender, RoutedEventArgs e)
    {
        var edited = ViewModel.ApplyTo(Original);
        if (string.IsNullOrWhiteSpace(edited.Value))
        {
            MessageBox.Show(
                this,
                LocalizationService.Instance.T("Value"),
                LocalizationService.Instance.T("AppTitle"),
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        ResultRule = edited;
        DialogResult = true;
    }
}
