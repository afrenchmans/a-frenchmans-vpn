using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using VpnClient.UI.ViewModels;

namespace VpnClient.UI.Views;

public partial class ServersView : System.Windows.Controls.UserControl
{
    private ServersViewModel? _subscribedViewModel;
    private ServerItemViewModel? _viewportAnchor;

    public ServersView()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (DataContext is not ServersViewModel vm)
        {
            return;
        }

        if (!ReferenceEquals(_subscribedViewModel, vm))
        {
            if (_subscribedViewModel is not null)
            {
                Unsubscribe(_subscribedViewModel);
            }

            _subscribedViewModel = vm;
            vm.ScrollToServerRequested += OnScrollToServerRequested;
            vm.BackgroundReorderStarting += OnBackgroundReorderStarting;
            vm.BackgroundReorderCompleted += OnBackgroundReorderCompleted;
        }

        // Список уже загружен на старте приложения; повторный запрос на каждое открытие
        // вкладки занимает секунды и сбрасывает выбор пользователя.
        await vm.EnsureLoadedAsync();
        if (vm.SelectedServer is { } selected)
        {
            ScrollToServer(selected);
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_subscribedViewModel is null)
        {
            return;
        }

        Unsubscribe(_subscribedViewModel);
        _subscribedViewModel = null;
    }

    private void Unsubscribe(ServersViewModel vm)
    {
        vm.ScrollToServerRequested -= OnScrollToServerRequested;
        vm.BackgroundReorderStarting -= OnBackgroundReorderStarting;
        vm.BackgroundReorderCompleted -= OnBackgroundReorderCompleted;
    }

    private void OnBackgroundReorderStarting(object? sender, EventArgs e)
    {
        _viewportAnchor = FindTopVisibleServer();
    }

    private void OnBackgroundReorderCompleted(object? sender, EventArgs e)
    {
        var anchor = _viewportAnchor;
        _viewportAnchor = null;
        if (anchor is not null)
        {
            ScrollToServer(anchor);
        }
    }

    private ServerItemViewModel? FindTopVisibleServer()
    {
        if (!ServersList.IsVisible || ServersList.ActualHeight <= 0 || ServersList.ActualWidth <= 0)
        {
            return null;
        }

        // Probe a few points below the top edge: with grouping the first rows can be group headers.
        var x = Math.Min(24, ServersList.ActualWidth / 2);
        var maxY = Math.Min(ServersList.ActualHeight, 160);
        for (var y = 6.0; y < maxY; y += 14)
        {
            var hit = VisualTreeHelper.HitTest(ServersList, new System.Windows.Point(x, y));
            for (var current = hit?.VisualHit; current is not null; current = VisualTreeHelper.GetParent(current))
            {
                if (current is System.Windows.Controls.ListViewItem { DataContext: ServerItemViewModel server })
                {
                    return server;
                }
            }
        }

        return null;
    }

    private void OnScrollToServerRequested(object? sender, ServerItemViewModel server)
    {
        ScrollToServer(server);
    }

    private void ScrollToServer(ServerItemViewModel server)
    {
        _ = Dispatcher.BeginInvoke(
            new Action(() => ServersList.ScrollIntoView(server)),
            DispatcherPriority.Background);
    }

    private void OnServerDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || IsInsideButton(e.OriginalSource as DependencyObject))
        {
            return;
        }

        if (DataContext is ServersViewModel vm
            && sender is System.Windows.Controls.ListViewItem { DataContext: ServerItemViewModel server })
        {
            vm.ActivateServer(server);
            e.Handled = true;
        }
    }

    private void OnServersListPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter
            && DataContext is ServersViewModel vm
            && vm.SelectedServer is not null)
        {
            vm.ActivateServer(vm.SelectedServer);
            e.Handled = true;
        }
    }

    private static bool IsInsideButton(DependencyObject? source)
    {
        for (var current = source; current is not null;)
        {
            if (current is ButtonBase)
            {
                return true;
            }

            current = current is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(current) ?? LogicalTreeHelper.GetParent(current)
                : LogicalTreeHelper.GetParent(current);
        }

        return false;
    }

    private void OnAddServerClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not ServersViewModel vm)
        {
            return;
        }

        vm.ClearStatus();
        var dialog = new AddServerDialog
        {
            DataContext = vm,
            Owner = Window.GetWindow(this),
        };
        dialog.ShowDialog();
    }
}
