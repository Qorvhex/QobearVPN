using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using QobearVPN.App.Controls;
using QobearVPN.App.Services;
using QobearVPN.App.Themes;
using QobearVPN.App.ViewModels;
using QobearVPN.App.Views.Dialogs;
using QobearVPN.Core.Models;

namespace QobearVPN.App;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm;
    private TrayIconService? _tray;
    private bool _explicitExit;
    private bool _inSizeMove;
    private int _sidebarTier = -1;
    private ConnectionPhase? _lastShellPhase;

    public MainWindow(MainViewModel vm, bool startMinimized)
    {
        InitializeComponent();
        _vm = vm;

        ConnectViewHost.Bind(vm);
        ServersViewHost.Bind(vm);
        SplitViewHost.Bind(vm);
        SettingsViewHost.Bind(vm);
        LogsViewHost.Bind(vm);
        OnboardingHost.Bind(vm);

        vm.CustomAuthRequested += profile => Dispatcher.BeginInvoke(() =>
        {
            var dlg = new CustomAuthDialog(vm, profile) { Owner = this };
            dlg.ShowDialog();
        });

        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.Connection))
            {
                if (_lastShellPhase == vm.Connection.Phase) return;
                RefreshShell();
            }
            else if (e.PropertyName is nameof(MainViewModel.Catalog) or nameof(MainViewModel.Settings) or
                     nameof(MainViewModel.ActiveTab) or nameof(MainViewModel.BannerMessage) or
                     nameof(MainViewModel.Strings) or nameof(MainViewModel.ServiceRunning) or
                     nameof(MainViewModel.IsDarkTheme))
            {
                RefreshShell();
            }
        };

        SourceInitialized += (_, _) =>
        {
            ThemeManager.ApplyDwmTitleBar(this, vm.IsDarkTheme);
            HwndSource.FromHwnd(new WindowInteropHelper(this).Handle)?.AddHook(ResizeHookWndProc);
        };

        _tray = new TrayIconService(
            onOpenWindow: () => Dispatcher.BeginInvoke(RestoreFromTray),
            onQuickConnect: () => Dispatcher.BeginInvoke(() =>
            {
                RestoreFromTray();
                vm.ConnectAutoBest(switchToConnectTab: true);
            }),
            onDisconnect: () => Dispatcher.BeginInvoke(() => _ = vm.DisconnectAsync()),
            onSelectRegion: region => Dispatcher.BeginInvoke(() =>
            {
                if (!vm.Connection.Active) vm.SetBypassRegion(region);
            }),
            onExit: () => Dispatcher.BeginInvoke(ForceExitApplication));

        vm.AttachTray(_tray);

        PreviewKeyDown += OnWindowKeyDown;
        SizeChanged += OnShellSizeChanged;
        DragEnter += OnWindowDragEnter;
        DragLeave += OnWindowDragLeave;
        DragOver += OnWindowDragOver;
        Drop += OnWindowDrop;

        RefreshShell();

        if (startMinimized)
        {
            WindowState = WindowState.Minimized;
            Hide();
        }

        if (vm.Settings.OnboardingCompleted && vm.Settings.AutoConnectOnStartup && !vm.Connection.Active)
        {
            Loaded += (_, _) => vm.HandleDialClick();
        }
    }

    public void RestoreFromTray()
    {
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        Topmost = true;
        Topmost = false;
        Focus();
    }

    public void ForceExitApplication()
    {
        _explicitExit = true;
        _ = ExitAsync();
    }

    private async Task ExitAsync()
    {
        await _vm.ShutdownAsync().ConfigureAwait(false);
        await Dispatcher.InvokeAsync(() =>
        {
            _tray?.Dispose();
            _tray = null;
            _vm.Dispose();
            System.Windows.Application.Current.Shutdown();
        });
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_explicitExit && _vm.Settings.MinimizeToTray && _vm.Connection.Active)
        {
            e.Cancel = true;
            Hide();
            return;
        }
        if (!_explicitExit)
        {
            e.Cancel = true;
            ForceExitApplication();
            return;
        }
        base.OnClosing(e);
    }

    private void RefreshShell()
    {
        var s = _vm.Strings;
        var catalog = _vm.Catalog;
        var settings = _vm.Settings;
        var conn = _vm.Connection;

        FlowDirection = _vm.IsRtl ? System.Windows.FlowDirection.RightToLeft : System.Windows.FlowDirection.LeftToRight;
        _lastShellPhase = conn.Phase;
        ThemeManager.ApplyDwmTitleBar(this, _vm.IsDarkTheme);
        DragDropOverlayText.Text = s.DragDropHint;

        if (catalog.StorageError)
        {
            StorageErrorPanel.Visibility = Visibility.Visible;
            OnboardingHost.Visibility = Visibility.Collapsed;
            DesktopShell.Visibility = Visibility.Collapsed;
            StorageErrTitle.Text = s.StorageErrorTitle;
            StorageErrSub.Text = s.StorageErrorSub;
            ResetVaultBtn.Content = s.ResetVaultAction;
            return;
        }

        StorageErrorPanel.Visibility = Visibility.Collapsed;
        if (!settings.OnboardingCompleted)
        {
            OnboardingHost.Visibility = Visibility.Visible;
            DesktopShell.Visibility = Visibility.Collapsed;
            return;
        }

        OnboardingHost.Visibility = Visibility.Collapsed;
        DesktopShell.Visibility = Visibility.Visible;

        SidebarDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty,
            conn.Phase == ConnectionPhase.Connected ? "StatusConnectedBrush" : "NothingRedBrush");

        ApplyNavButton(NavConnectBtn, s.NavConnect, _vm.ActiveTab == NavTab.Connect);
        ApplyNavButton(NavServersBtn, s.NavServers, _vm.ActiveTab == NavTab.Servers);
        ApplyNavButton(NavSplitBtn, s.NavSplit, _vm.ActiveTab == NavTab.Split);
        ApplyNavButton(NavSettingsBtn, s.NavSettings, _vm.ActiveTab == NavTab.Settings);
        ApplyNavButton(NavLogsBtn, s.NavLogs, _vm.ActiveTab == NavTab.Logs);

        ConnectViewHost.Visibility = _vm.ActiveTab == NavTab.Connect ? Visibility.Visible : Visibility.Collapsed;
        ServersViewHost.Visibility = _vm.ActiveTab == NavTab.Servers ? Visibility.Visible : Visibility.Collapsed;
        SplitViewHost.Visibility = _vm.ActiveTab == NavTab.Split ? Visibility.Visible : Visibility.Collapsed;
        SettingsViewHost.Visibility = _vm.ActiveTab == NavTab.Settings ? Visibility.Visible : Visibility.Collapsed;
        LogsViewHost.Visibility = _vm.ActiveTab == NavTab.Logs ? Visibility.Visible : Visibility.Collapsed;

        SidebarServiceStatus.Text = _vm.ServiceRunning
            ? (s.Fa ? "● سرویس پس‌زمینه فعال" : "● Service Active")
            : (s.Fa ? "○ حالت Portable (UAC)" : "○ Portable Helper Mode");
        SidebarServiceStatus.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty,
            _vm.ServiceRunning ? "StatusConnectedBrush" : "TextSecondaryBrush");

        SidebarModeSummary.Text = settings.ConnectionMode == ConnectionMode.Proxy
            ? $"PROXY :{settings.ProxyPort} · {settings.BypassRegion.ToId().ToUpperInvariant()}"
            : $"WINTUN VPN · {settings.BypassRegion.ToId().ToUpperInvariant()}";

        // Toast Banner
        if (!string.IsNullOrWhiteSpace(_vm.BannerMessage))
        {
            bool isErr = _vm.BannerMessage.Contains("ERROR", StringComparison.OrdinalIgnoreCase) ||
                         _vm.BannerMessage.Contains("FAILED", StringComparison.OrdinalIgnoreCase) ||
                         _vm.BannerMessage is "ELEVATION_REQUIRED" or "ACCOUNT_REQUIRED" or "PROTON_ACCOUNT_REQUIRED" or "NO_PROFILES";
            ToastText.Text = s.BannerText(_vm.BannerMessage);
            ToastDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, isErr ? "NothingRedBrush" : "StatusConnectedBrush");
            ToastBanner.SetResourceReference(System.Windows.Controls.Border.BorderBrushProperty, isErr ? "NothingRedBrush" : "StatusConnectedBrush");
            ToastBanner.Visibility = Visibility.Visible;
        }
        else
        {
            ToastBanner.Visibility = Visibility.Collapsed;
        }
    }

    private void ApplyNavButton(System.Windows.Controls.Button btn, string label, bool active)
    {
        if (!Equals(btn.Content, label))
            btn.Content = label;
        if (!Equals(btn.Tag, active))
        {
            btn.Tag = active;
            btn.Style = (Style)FindResource(active ? "NothingNavActiveButton" : "NothingNavButton");
        }
        btn.HorizontalContentAlignment = System.Windows.HorizontalAlignment.Left;
        btn.HorizontalAlignment = System.Windows.HorizontalAlignment.Stretch;
    }

    private IntPtr ResizeHookWndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int WmEnterSizeMove = 0x0231;
        const int WmExitSizeMove = 0x0232;
        if (msg == WmEnterSizeMove && !_inSizeMove)
        {
            _inSizeMove = true;
            DotMatrixConnectDial.SetResizeSuspended(true);
        }
        else if (msg == WmExitSizeMove && _inSizeMove)
        {
            _inSizeMove = false;
            DotMatrixConnectDial.SetResizeSuspended(false);
        }
        return IntPtr.Zero;
    }

    private void OnShellSizeChanged(object sender, SizeChangedEventArgs e)
    {
        double w = e.NewSize.Width;
        int tier = w < 720 ? 0 : (w < 900 ? 1 : 2);
        if (tier == _sidebarTier) return;
        _sidebarTier = tier;

        if (tier == 0)
        {
            SidebarCol.Width = new GridLength(156);
            SidebarPanel.Padding = new Thickness(10, 14, 10, 12);
        }
        else if (tier == 1)
        {
            SidebarCol.Width = new GridLength(192);
            SidebarPanel.Padding = new Thickness(12, 16, 12, 14);
        }
        else
        {
            SidebarCol.Width = new GridLength(228);
            SidebarPanel.Padding = new Thickness(14, 18, 14, 14);
        }
    }

    private void OnWindowKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Control) == 0) return;
        switch (e.Key)
        {
            case Key.K:
                _vm.HandleDialClick();
                e.Handled = true;
                break;
            case Key.D1:
                _vm.ActiveTab = NavTab.Connect;
                e.Handled = true;
                break;
            case Key.D2:
                _vm.ActiveTab = NavTab.Servers;
                e.Handled = true;
                break;
            case Key.D3:
                _vm.ActiveTab = NavTab.Split;
                e.Handled = true;
                break;
            case Key.D4:
                _vm.ActiveTab = NavTab.Settings;
                e.Handled = true;
                break;
            case Key.D5:
            case Key.L:
                _vm.ActiveTab = NavTab.Logs;
                e.Handled = true;
                break;
            case Key.O:
                var dlg = new Microsoft.Win32.OpenFileDialog
                {
                    Title = _vm.Strings.ImportOvpn,
                    Multiselect = true,
                    Filter = "OpenVPN Profiles (*.ovpn;*.ovpn.txt;*.zip)|*.ovpn;*.ovpn.txt;*.zip",
                };
                if (dlg.ShowDialog() == true && dlg.FileNames.Length > 0)
                    _vm.ImportFiles(dlg.FileNames);
                e.Handled = true;
                break;
        }
    }

    private static bool HasSupportedDropFiles(System.Windows.IDataObject data)
    {
        if (!data.GetDataPresent(System.Windows.DataFormats.FileDrop)) return false;
        var files = data.GetData(System.Windows.DataFormats.FileDrop) as string[];
        return files?.Any(f =>
            f.EndsWith(".ovpn", StringComparison.OrdinalIgnoreCase) ||
            f.EndsWith(".ovpn.txt", StringComparison.OrdinalIgnoreCase) ||
            f.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) == true;
    }

    private void OnWindowDragEnter(object sender, System.Windows.DragEventArgs e)
    {
        if (HasSupportedDropFiles(e.Data))
        {
            e.Effects = System.Windows.DragDropEffects.Copy;
            DragDropOverlay.Visibility = Visibility.Visible;
        }
        else
        {
            e.Effects = System.Windows.DragDropEffects.None;
        }
        e.Handled = true;
    }

    private void OnWindowDragOver(object sender, System.Windows.DragEventArgs e)
    {
        e.Effects = HasSupportedDropFiles(e.Data) ? System.Windows.DragDropEffects.Copy : System.Windows.DragDropEffects.None;
        e.Handled = true;
    }

    private void OnWindowDragLeave(object sender, System.Windows.DragEventArgs e)
    {
        DragDropOverlay.Visibility = Visibility.Collapsed;
    }

    private void OnWindowDrop(object sender, System.Windows.DragEventArgs e)
    {
        DragDropOverlay.Visibility = Visibility.Collapsed;
        if (!HasSupportedDropFiles(e.Data)) return;
        if (e.Data.GetData(System.Windows.DataFormats.FileDrop) is string[] files && files.Length > 0)
        {
            _vm.ImportFiles(files);
        }
        e.Handled = true;
    }

    private void OnNavConnect(object sender, RoutedEventArgs e) => _vm.ActiveTab = NavTab.Connect;
    private void OnNavServers(object sender, RoutedEventArgs e) => _vm.ActiveTab = NavTab.Servers;
    private void OnNavSplit(object sender, RoutedEventArgs e) => _vm.ActiveTab = NavTab.Split;
    private void OnNavSettings(object sender, RoutedEventArgs e) => _vm.ActiveTab = NavTab.Settings;
    private void OnNavLogs(object sender, RoutedEventArgs e) => _vm.ActiveTab = NavTab.Logs;
    private void OnDismissBanner(object sender, MouseButtonEventArgs e) => _vm.ClearBanner();
    private void OnResetVaultClick(object sender, RoutedEventArgs e) => _vm.ResetStorage();

    private void OnOpenTelegram(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo("https://t.me/Qorvhex_Channel") { UseShellExecute = true });
        }
        catch { }
    }
}
