using System.Windows.Controls;

namespace VpnClient.UI.Views;

public partial class SourcesView : System.Windows.Controls.UserControl
{
    public SourcesView()
    {
        InitializeComponent();
        Loaded += async (_, _) =>
        {
            if (DataContext is ViewModels.SourcesViewModel vm)
            {
                await vm.RefreshAsync();
            }
        };
    }
}
