using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using VpnClient.Contracts;
using VpnClient.UI.ViewModels;
using Wpf.Ui.Tray;
using NotifyIcon = Wpf.Ui.Tray.Controls.NotifyIcon;

namespace VpnClient.UI.Services;

public enum TrayNotificationKind
{
    Info,
    Error,
}

public sealed class TrayService : IDisposable
{
    private readonly LocalizationService _loc = LocalizationService.Instance;
    private readonly SettingsService _settings;
    private static readonly Lazy<System.Windows.Media.Imaging.BitmapFrame?> TrayLogo = new(LoadTrayLogo);

    private NotifyIcon? _icon;
    private Window? _window;
    private DashboardViewModel? _dashboard;
    private ServersViewModel? _servers;
    private ProgramsViewModel? _programs;
    private bool _quitting;
    private bool _disposed;
    private TunnelState _renderedState = TunnelState.Disconnected;

    public TrayService(SettingsService settings)
    {
        _settings = settings;
    }

    public bool Quitting => _quitting;

    public void Attach(NotifyIcon icon, Window window, DashboardViewModel dashboard, ServersViewModel servers, ProgramsViewModel programs)
    {
        _icon = icon;
        _window = window;
        _dashboard = dashboard;
        _servers = servers;
        _programs = programs;

        _icon.Icon = CreateStateIcon(TunnelState.Disconnected);
        _icon.TooltipText = SafeTooltip(_loc.T("AppTitle") + " — " + _loc.T("StateDisconnected"));
        _icon.FocusOnLeftClick = true;
        _icon.MenuOnRightClick = true;
#pragma warning disable CS8622 // WPF-UI event nullable annotations differ between generated package versions.
        _icon.LeftClick += (_, _) => RestoreWindow();
        _icon.LeftDoubleClick += (_, _) => RestoreWindow();
#pragma warning restore CS8622

        RebuildMenu();

        dashboard.PropertyChanged += (_, _) => OnDashboardChanged();
        servers.PropertyChanged += (_, _) => RebuildMenu();
        servers.Servers.CollectionChanged += (_, _) => RebuildMenu();
        programs.PropertyChanged += (_, _) => RebuildMenu();
        programs.Profiles.CollectionChanged += (_, _) => RebuildMenu();
        _loc.LanguageChanged += (_, _) => RebuildMenu();

        if (!_icon.IsRegistered)
        {
            _icon.Register();
        }
    }

    public void CloseToTray()
    {
        _window?.Hide();
    }

    public void RestoreWindow()
    {
        if (_window is null)
        {
            return;
        }

        void Show()
        {
            _window.Show();
            _window.WindowState = WindowState.Normal;
            _window.Activate();
            _window.Topmost = true;
            _window.Topmost = false;
            _window.Focus();
        }

        if (_window.Dispatcher.CheckAccess())
        {
            Show();
        }
        else
        {
            _window.Dispatcher.Invoke(Show);
        }
    }

    public void Quit()
    {
        _quitting = true;
        _window?.Dispatcher.Invoke(() =>
        {
            _window.Close();
        });
    }

    public void ShowNotification(string title, string message, TrayNotificationKind kind = TrayNotificationKind.Info)
    {
        if (_icon is null || !_settings.Current.Notifications || _disposed)
        {
            return;
        }

        var sanitizedTitle = SafeTooltip(IpcService.Sanitize(title));
        var safeTitle = sanitizedTitle.Length <= 63 ? sanitizedTitle : sanitizedTitle[..63];
        var safeMessage = SafeTooltip(IpcService.Sanitize(message));
        if (safeMessage.Length > 255)
        {
            safeMessage = safeMessage[..255];
        }

        void Show()
        {
            ShowShellNotification(safeTitle, safeMessage, kind == TrayNotificationKind.Error ? NiifError : NiifInfo);
        }

        if (_icon.Dispatcher.CheckAccess())
        {
            Show();
        }
        else
        {
            _icon.Dispatcher.Invoke(Show);
        }
    }

    private static void ShowShellNotification(string title, string message, int infoFlags)
    {
        System.Windows.Interop.HwndSource? source = null;
        try
        {
            source = new System.Windows.Interop.HwndSource(new System.Windows.Interop.HwndSourceParameters("VpnClient.Notification", 0, 0)
            {
                ParentWindow = new nint(-3),
                WindowStyle = 0,
            });

            var data = new NotifyIconData
            {
                CbSize = System.Runtime.InteropServices.Marshal.SizeOf<NotifyIconData>(),
                Hwnd = source.Handle,
                Uid = 1,
                Uflags = NifInfo,
                SzInfo = Truncate(message, 255),
                SzInfoTitle = Truncate(title, 63),
                DwInfoFlags = infoFlags,
                SzTip = string.Empty,
                UversionOrTimeout = 5000,
                GuidItem = Guid.Empty,
            };

            if (!ShellNotifyIcon(NimAdd, ref data))
            {
                source.Dispose();
                return;
            }

            var sourceToDispose = source;
            var dispatcher = sourceToDispose.Dispatcher;
            System.Threading.Timer? disposeTimer = null;
            disposeTimer = new System.Threading.Timer(
                _ =>
                {
                    try
                    {
                        var deleteData = data;
                        _ = ShellNotifyIcon(NimDelete, ref deleteData);
                    }
                    catch
                    {
                        // Notification cleanup must not affect VPN state.
                    }
                    finally
                    {
                        try
                        {
                            // HwndSource.Dispose must run on the thread that created the window.
                            if (!dispatcher.HasShutdownStarted && !dispatcher.HasShutdownFinished)
                            {
                                dispatcher.BeginInvoke(
                                    System.Windows.Threading.DispatcherPriority.Send,
                                    new Action(() =>
                                    {
                                        try
                                        {
                                            sourceToDispose.Dispose();
                                        }
                                        catch
                                        {
                                            // Notification cleanup must not affect VPN state.
                                        }
                                    }));
                            }
                        }
                        catch
                        {
                            // Notification cleanup must not affect VPN state.
                        }
                        finally
                        {
                            disposeTimer?.Dispose();
                        }
                    }
                },
                null,
                TimeSpan.FromSeconds(6),
                Timeout.InfiniteTimeSpan);
            source = null;
        }
        catch
        {
            source?.Dispose();
            // Notifications must never affect VPN state.
        }
    }

    private static string Truncate(string value, int length) => value.Length <= length ? value : value[..length];

    private const uint NimAdd = 0x00000000;
    private const uint NimDelete = 0x00000002;
    private const uint NifInfo = 0x00000010;
    private const int NiifInfo = 0x00000001;
    private const int NiifError = 0x00000003;

    [System.Runtime.InteropServices.DllImport("shell32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true, EntryPoint = "Shell_NotifyIconW")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool ShellNotifyIcon(uint message, ref NotifyIconData data);

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private struct NotifyIconData
    {
        public int CbSize;
        public nint Hwnd;
        public uint Uid;
        public uint Uflags;
        public uint UcallbackMessage;
        public nint Hicon;
        [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.ByValTStr, SizeConst = 128)]
        public string SzTip;
        public uint DwState;
        public uint DwStateMask;
        [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.ByValTStr, SizeConst = 256)]
        public string SzInfo;
        public uint UversionOrTimeout;
        [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.ByValTStr, SizeConst = 64)]
        public string SzInfoTitle;
        public int DwInfoFlags;
        public Guid GuidItem;
        public nint HballoonIcon;
    }

    private void OnDashboardChanged()
    {
        if (_dashboard is null)
        {
            return;
        }

        var state = _dashboard.State;
        if (_renderedState != state)
        {
            _renderedState = state;
            if (_icon is not null)
            {
                _icon.Icon = CreateStateIcon(state);
            }

            var notificationKey = state switch
            {
                TunnelState.Connected => "NotificationConnected",
                TunnelState.Disconnected => "NotificationDisconnected",
                TunnelState.Failed => "NotificationFailed",
                TunnelState.Reconnecting => "NotificationReconnecting",
                _ => null,
            };

            if (notificationKey is not null)
            {
                var body = _dashboard.CurrentServerName ?? _dashboard.StatusMessage;
                ShowNotification(_loc.T(notificationKey), body ?? string.Empty, state == TunnelState.Failed ? TrayNotificationKind.Error : TrayNotificationKind.Info);
            }
        }

        UpdateTooltip();
        RebuildMenu();
    }

    private void UpdateTooltip()
    {
        if (_icon is null || _dashboard is null)
        {
            return;
        }

        var state = _loc.T(DashboardViewModel.StateKey(_dashboard.State));
        var server = string.IsNullOrWhiteSpace(_dashboard.CurrentServerName) ? _loc.T("NoData") : _dashboard.CurrentServerName;
        var mode = _dashboard.Mode == VpnConnectionMode.Tunnel ? _loc.T("Tunnel") : _loc.T("SystemProxy");
        var session = _dashboard.SessionTrafficText;
        var text = $"{_loc.T("AppTitle")} — {state}; {server}; {mode}; {session}";
        _icon.TooltipText = SafeTooltip(IpcService.Sanitize(text));
    }

    private void RebuildMenu()
    {
        if (_icon is null || _dashboard is null || _servers is null || _programs is null)
        {
            return;
        }

        void Build()
        {
            var menu = new ContextMenu();
            var state = _loc.T(DashboardViewModel.StateKey(_dashboard.State));
            var serverName = string.IsNullOrWhiteSpace(_dashboard.CurrentServerName) ? _loc.T("NoData") : _dashboard.CurrentServerName;
            var profileName = _programs.SelectedProfile?.Name ?? _loc.T("NoData");

            menu.Items.Add(Disabled($"{_loc.T("TrayStatus")}: {state}"));
            menu.Items.Add(Disabled($"{_loc.T("TrayServer")}: {IpcService.Sanitize(serverName)}"));
            menu.Items.Add(Disabled($"{_loc.T("TrayProfile")}: {IpcService.Sanitize(profileName)}"));
            menu.Items.Add(new Separator());

            menu.Items.Add(Item(_loc.T("TrayConnect"), _dashboard.ConnectCommand));
            menu.Items.Add(Item(_loc.T("TrayDisconnect"), _dashboard.DisconnectCommand));
            menu.Items.Add(Item(_loc.T("TrayConnectBest"), _dashboard.ConnectBestCommand));
            menu.Items.Add(new Separator());

            var serverMenu = new MenuItem { Header = _loc.T("TrayServer") };
            foreach (var server in _servers.Servers.Take(50))
            {
                var serverId = server.Id;
                var label = IpcService.Sanitize(server.DisplayName);
                var serverItem = Item(label, null);
                serverItem.IsChecked = string.Equals(_dashboard.SelectedServerId, serverId, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(_servers.SelectedServer?.Id, serverId, StringComparison.OrdinalIgnoreCase);
                serverItem.Click += (_, _) =>
                {
                    _dashboard.SelectedServerId = serverId;
                    _servers.SelectedServer = server;
                };
                serverMenu.Items.Add(serverItem);
            }

            if (serverMenu.Items.Count == 0)
            {
                serverMenu.Items.Add(Disabled(_loc.T("NoData")));
            }

            menu.Items.Add(serverMenu);

            var profileMenu = new MenuItem { Header = _loc.T("TrayProfile") };
            foreach (var profile in _programs.Profiles)
            {
                var profileId = profile.Id;
                var profileItem = Item(IpcService.Sanitize(profile.Name), null);
                profileItem.IsChecked = string.Equals(_programs.SelectedProfile?.Id, profileId, StringComparison.Ordinal);
                profileItem.Click += async (_, _) =>
                {
                    try
                    {
                        await _programs.SelectProfileAsync(profileId, CancellationToken.None).ConfigureAwait(true);
                    }
                    catch
                    {
                        // Tray не должен падать; ошибка отображается в UI.
                    }
                };
                profileMenu.Items.Add(profileItem);
            }

            if (profileMenu.Items.Count == 0)
            {
                profileMenu.Items.Add(Disabled(_loc.T("NoData")));
            }

            menu.Items.Add(profileMenu);

            var modeMenu = new MenuItem { Header = _loc.T("TrayMode") };
            var tun = Item(_loc.T("Tunnel"), null);
            tun.IsChecked = _dashboard.Mode == VpnConnectionMode.Tunnel;
            tun.Click += (_, _) => _dashboard.Mode = VpnConnectionMode.Tunnel;
            var proxy = Item(_loc.T("SystemProxy"), null);
            proxy.IsChecked = _dashboard.Mode == VpnConnectionMode.SystemProxy;
            proxy.Click += (_, _) => _dashboard.Mode = VpnConnectionMode.SystemProxy;
            modeMenu.Items.Add(tun);
            modeMenu.Items.Add(proxy);
            menu.Items.Add(modeMenu);
            menu.Items.Add(new Separator());

            menu.Items.Add(Item(_loc.T("TrayOpen"), _dashboard.RestoreWindowCommand));
            menu.Items.Add(Item(_loc.T("TrayQuit"), _dashboard.QuitCommand));
            _icon.Menu = menu;
            _icon.DataContext = _dashboard;
        }

        if (_icon.Dispatcher.CheckAccess())
        {
            Build();
        }
        else
        {
            _icon.Dispatcher.Invoke(Build);
        }
    }

    private static MenuItem Item(string? header, System.Windows.Input.ICommand? command)
    {
        return new MenuItem { Header = SafeTooltip(header), Command = command };
    }

    private static MenuItem Disabled(string header)
    {
        return new MenuItem { Header = SafeTooltip(header), IsEnabled = false };
    }

    private static string SafeTooltip(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        var sanitized = IpcService.Sanitize(value) ?? string.Empty;
        return sanitized.Length <= 240 ? sanitized : sanitized[..240];
    }

    private static System.Windows.Media.Imaging.RenderTargetBitmap CreateStateIcon(TunnelState state)
    {
        var color = state switch
        {
            TunnelState.Connected => System.Windows.Media.Color.FromRgb(0x2E, 0xC4, 0x6B),
            TunnelState.Connecting or TunnelState.Checking or TunnelState.Reconnecting or TunnelState.Disconnecting => System.Windows.Media.Color.FromRgb(0xF5, 0xB9, 0x42),
            TunnelState.Failed => System.Windows.Media.Color.FromRgb(0xE5, 0x48, 0x4D),
            _ => System.Windows.Media.Color.FromRgb(0x8A, 0x8A, 0x8A),
        };

        var brush = new SolidColorBrush(color);
        brush.Freeze();

        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            var logo = TrayLogo.Value;
            if (logo is not null)
            {
                context.DrawImage(logo, new Rect(0, 0, 16, 16));
                var badgeBack = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x0A, 0x10, 0x29));
                badgeBack.Freeze();
                context.DrawEllipse(badgeBack, null, new System.Windows.Point(11.5, 11.5), 4.3, 4.3);
                context.DrawEllipse(brush, null, new System.Windows.Point(11.5, 11.5), 3, 3);
            }
            else
            {
                context.DrawEllipse(brush, null, new System.Windows.Point(8, 8), 6, 6);
                context.DrawEllipse(null, new System.Windows.Media.Pen(System.Windows.Media.Brushes.White, 1), new System.Windows.Point(8, 8), 6, 6);
            }
        }

        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(16, 16, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }

    private static System.Windows.Media.Imaging.BitmapFrame? LoadTrayLogo()
    {
        try
        {
            var resource = System.Windows.Application.GetResourceStream(
                new Uri("pack://application:,,,/Resources/vpn-logo.png", UriKind.Absolute));
            if (resource is null)
            {
                return null;
            }

            using var stream = resource.Stream;
            var frame = System.Windows.Media.Imaging.BitmapFrame.Create(
                stream,
                System.Windows.Media.Imaging.BitmapCreateOptions.None,
                System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
            frame.Freeze();
            return frame;
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or UriFormatException or InvalidOperationException or ArgumentException)
        {
            return null;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _icon?.Dispose();
        _icon = null;
    }
}

