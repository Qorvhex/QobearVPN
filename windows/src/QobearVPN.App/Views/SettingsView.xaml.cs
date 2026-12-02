using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using QobearVPN.App.ViewModels;
using QobearVPN.App.Views.Dialogs;
using QobearVPN.Core.Models;
using QobearVPN.Core.Storage;

namespace QobearVPN.App.Views;

public partial class SettingsView : System.Windows.Controls.UserControl
{
    private MainViewModel? _vm;
    private bool? _lastVpnActive;
    private bool? _settingsTwoCol;
    private int _bypassCols = -1;

    public SettingsView()
    {
        InitializeComponent();
        SizeChanged += (_, e) => ApplyResponsiveLayout(e.NewSize.Width);
    }

    public void Bind(MainViewModel vm)
    {
        _vm = vm;
        vm.AccountSettingsRedirectRequested += () => Dispatcher.BeginInvoke(() => MainScroll.ScrollToTop());
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.Connection))
            {
                if (_lastVpnActive == vm.Connection.Active) return;
                RefreshUi();
            }
            else if (e.PropertyName is nameof(MainViewModel.Catalog) or nameof(MainViewModel.Settings) or
                     nameof(MainViewModel.Strings) or nameof(MainViewModel.ServiceInstalled) or
                     nameof(MainViewModel.ServiceRunning))
            {
                RefreshUi();
            }
        };
        RefreshUi();
    }

    private void RefreshUi()
    {
        if (_vm == null) return;
        var s = _vm.Strings;
        var settings = _vm.Settings;
        var catalog = _vm.Catalog;
        bool vpnActive = _vm.Connection.Active;
        _lastVpnActive = vpnActive;

        FlowDirection = _vm.IsRtl ? System.Windows.FlowDirection.RightToLeft : System.Windows.FlowDirection.LeftToRight;

        TitleText.Text = s.SettingsTitle;
        TbSectionHeader.Text = s.SectionAccount;
        ProtonSectionHeader.Text = s.SectionProtonAccount;
        AddTbAccountBtn.Content = $"+ {s.AddAccount}";
        AddProtonAccountBtn.Content = $"+ {s.AddProtonAccount}";

        RebuildAccountList(TbAccountsList, catalog.AccountsFor(AccountProvider.TunnelBear), catalog.ActiveAccountId, AccountProvider.TunnelBear);
        RebuildAccountList(ProtonAccountsList, catalog.AccountsFor(AccountProvider.Proton), catalog.ActiveProtonAccountId, AccountProvider.Proton);

        NetworkSectionHeader.Text = s.SectionNetwork;
        LockedHintBanner.Visibility = vpnActive ? Visibility.Visible : Visibility.Collapsed;
        LockedHintText.Text = s.VpnConnectedLockedHint;

        ConnectionModeCaption.Text = s.ConnectionModeLabel;
        ApplyChoiceButton(ModeVpnBtn, s.ModeVpnLabel, settings.ConnectionMode == ConnectionMode.Vpn, enabled: !vpnActive);
        ApplyChoiceButton(ModeProxyBtn, s.ModeProxyLabel, settings.ConnectionMode == ConnectionMode.Proxy, enabled: !vpnActive);

        ProxySettingsPanel.Visibility = settings.ConnectionMode == ConnectionMode.Proxy ? Visibility.Visible : Visibility.Collapsed;
        ProxyPortLabel.Text = s.ProxyPortLabel;
        ProxyPortHint.Text = s.ProxyEndpointHint(settings.ProxyPort);
        ProxyPortValue.Text = $":{settings.ProxyPort}";
        EditProxyPortBtn.Content = s.Fa ? "تغییر پورت" : "Edit Port";
        EditProxyPortBtn.IsEnabled = !vpnActive;

        AutoSysProxyLabel.Text = s.Fa ? "تنظیم خودکار پروکسی سیستم ویندوز" : "Auto-set Windows System Proxy";
        AutoSysProxySub.Text = s.Fa
            ? "هنگام اتصال پروکسی ویندوز را خودکار روی 127.0.0.1 تنظیم و هنگام قطع پاک می‌کند"
            : "Sets Windows Internet Settings proxy on connect and restores on disconnect";
        AutoSysProxyToggle.IsChecked = settings.AutoSystemProxy;
        AutoSysProxyToggle.IsEnabled = !vpnActive;

        AdBlockLabel.Text = s.AdBlockLabel;
        AdBlockSub.Text = s.AdBlockSub;
        AdBlockToggle.IsChecked = settings.AdBlockEnabled;
        AdBlockToggle.IsEnabled = !vpnActive;

        BypassRegionLabel.Text = s.ChooseBypassTitle;
        BypassRegionButtons.Children.Clear();
        foreach (var r in Enum.GetValues<BypassRegion>())
        {
            var btn = new System.Windows.Controls.Button { Margin = new Thickness(3) };
            ApplyChoiceButton(btn, $"{r.Flag()} {s.RegionTitle(r)}", settings.BypassRegion == r, enabled: !vpnActive);
            var captured = r;
            btn.Click += (_, _) => _vm.SetBypassRegion(captured);
            BypassRegionButtons.Children.Add(btn);
        }

        DnsLabel.Text = s.DnsLabel;
        DnsButtonsPanel.Children.Clear();
        foreach (var preset in Enum.GetValues<DnsPreset>())
        {
            var btn = new System.Windows.Controls.Button { Margin = new Thickness(0, 0, 8, 6) };
            ApplyChoiceButton(btn, preset.ToId().ToUpperInvariant(), settings.DnsPreset == preset, enabled: !vpnActive);
            var captured = preset;
            btn.Click += (_, _) =>
            {
                if (captured == DnsPreset.Custom) OpenCustomDnsDialog();
                else _vm.SetDns(captured, settings.CustomDns);
            };
            DnsButtonsPanel.Children.Add(btn);
        }

        LanBypassLabel.Text = s.LanBypassLabel;
        LanBypassToggle.IsChecked = settings.LanBypass;
        LanBypassToggle.IsEnabled = !vpnActive;

        AutoReconnectLabel.Text = s.AutoReconnectLabel;
        AutoReconnectToggle.IsChecked = settings.AutoReconnect;
        AutoReconnectToggle.IsEnabled = true;

        DpiBypassLabel.Text = s.DpiBypassLabel;
        DpiBypassSub.Text = s.DpiBypassSub;
        DpiBypassToggle.IsChecked = settings.DpiBypassEnabled;
        DpiBypassToggle.IsEnabled = !vpnActive;

        // Windows Section
        WindowsSectionHeader.Text = s.SectionWindows;
        StartWithWindowsLabel.Text = s.Fa ? "شروع خودکار هنگام روشن شدن ویندوز" : "Start with Windows (Minimized)";
        StartWithWindowsToggle.IsChecked = settings.StartWithWindows;

        AutoConnectStartupLabel.Text = s.Fa ? "اتصال خودکار بلافاصله پس از اجرای برنامه" : "Auto-Connect on Application Launch";
        AutoConnectStartupToggle.IsChecked = settings.AutoConnectOnStartup;

        MinimizeToTrayLabel.Text = s.Fa ? "بستن پنجره به سینی سیستم (System Tray)" : "Minimize to System Tray on Close";
        MinimizeToTrayToggle.IsChecked = settings.MinimizeToTray;

        if (_vm.ServiceRunning)
        {
            InstallServiceBtn.Content = s.Fa ? "● سرویس پس‌زمینه فعال است (بدون UAC)" : "● Background Service Active";
            InstallServiceBtn.IsEnabled = false;
        }
        else
        {
            InstallServiceBtn.Content = s.Fa ? "نصب / فعال‌سازی سرویس پس‌زمینه ویندوز" : "Install / Start Background Service";
            InstallServiceBtn.IsEnabled = true;
        }
        OpenWinProxyBtn.Content = s.Fa ? "تنظیمات پروکسی ویندوز" : "Windows Proxy Settings";
        ResetNetworkBtn.Content = s.Fa ? "بازنشانی اضطراری شبکه و پروکسی" : "Reset Proxy & Network Routes";

        // Appearance
        AppearanceSectionHeader.Text = s.SectionAppearance;
        ThemeCaption.Text = s.ThemeLabel;
        ApplyChoiceButton(ThemeDarkBtn, s.Fa ? "دارک Nothing" : "Nothing Dark", settings.ThemeMode == AppThemeMode.Dark, true);
        ApplyChoiceButton(ThemeLightBtn, s.Fa ? "لایت کاغذی" : "Paper Light", settings.ThemeMode == AppThemeMode.Light, true);
        ApplyChoiceButton(ThemeSystemBtn, s.Fa ? "سیستم" : "System", settings.ThemeMode == AppThemeMode.System, true);

        LanguageCaption.Text = s.LanguageLabel;
        ApplyChoiceButton(LangFaBtn, "فارسی", settings.Language == AppLanguage.Fa, true);
        ApplyChoiceButton(LangEnBtn, "English", settings.Language == AppLanguage.En, true);

        OpenLogsBtn.Content = s.ViewLogs;
    }

    private void RebuildAccountList(
        System.Windows.Controls.Panel container,
        IReadOnlyList<Account> accounts,
        string? activeId,
        AccountProvider provider)
    {
        container.Children.Clear();
        if (_vm == null) return;
        var s = _vm.Strings;

        foreach (var acc in accounts)
        {
            bool active = acc.Id == activeId;
            var row = new Border
            {
                Margin = new Thickness(0, 0, 0, 6),
                Padding = new Thickness(10, 8, 10, 8),
                CornerRadius = new CornerRadius(12),
                BorderThickness = new Thickness(1),
                Cursor = System.Windows.Input.Cursors.Hand,
            };
            row.SetResourceReference(Border.BackgroundProperty, "SurfaceElevatedBrush");
            row.SetResourceReference(Border.BorderBrushProperty, active ? "NothingRedBrush" : "BorderHairlineBrush");

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var dot = new TextBlock
            {
                Text = active ? "●" : "○",
                FontSize = 14,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0),
            };
            dot.SetResourceReference(TextBlock.ForegroundProperty, active ? "NothingRedBrush" : "TextSecondaryBrush");
            Grid.SetColumn(dot, 0);

            var infoSp = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var userTb = new TextBlock
            {
                Text = acc.Username,
                FontSize = 13,
                FlowDirection = System.Windows.FlowDirection.LeftToRight,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Left,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            userTb.SetResourceReference(TextBlock.FontFamilyProperty, "SpaceMonoFont");
            infoSp.Children.Add(userTb);

            if (acc.Auth == AuthState.Failed || !string.IsNullOrEmpty(acc.LastError))
            {
                var errTb = new TextBlock
                {
                    Text = string.IsNullOrEmpty(s.ErrorMessage(acc.LastError)) ? s.AccountWrongCredentials : s.ErrorMessage(acc.LastError),
                    FontSize = 11,
                    TextWrapping = TextWrapping.Wrap,
                };
                errTb.SetResourceReference(TextBlock.ForegroundProperty, "NothingRedBrush");
                infoSp.Children.Add(errTb);
            }
            else if (acc.Auth == AuthState.Accepted)
            {
                var okTb = new TextBlock { Text = s.AccountVerifiedBadge, FontSize = 10 };
                okTb.SetResourceReference(TextBlock.ForegroundProperty, "StatusConnectedBrush");
                infoSp.Children.Add(okTb);
            }
            Grid.SetColumn(infoSp, 1);

            var editBtn = new System.Windows.Controls.Button
            {
                Content = "✎",
                Style = (Style)FindResource("NothingSecondaryButton"),
                MinHeight = 30,
                Width = 32,
                Padding = new Thickness(0),
                Margin = new Thickness(6, 0, 4, 0),
            };
            var captured = acc;
            editBtn.Click += (_, e) =>
            {
                e.Handled = true;
                OpenAccountDialog(provider, captured);
            };
            Grid.SetColumn(editBtn, 2);

            var delBtn = new System.Windows.Controls.Button
            {
                Content = "✕",
                Style = (Style)FindResource("NothingSecondaryButton"),
                MinHeight = 30,
                Width = 32,
                Padding = new Thickness(0),
            };
            delBtn.Click += (_, e) =>
            {
                e.Handled = true;
                _vm.RemoveAccount(captured.Id);
            };
            Grid.SetColumn(delBtn, 3);

            grid.Children.Add(dot);
            grid.Children.Add(infoSp);
            grid.Children.Add(editBtn);
            grid.Children.Add(delBtn);
            row.Child = grid;

            row.MouseLeftButtonUp += (_, e) =>
            {
                if (e.OriginalSource is System.Windows.Controls.Button) return;
                _vm.SelectAccount(captured.Id);
            };
            container.Children.Add(row);
        }
    }

    private void ApplyChoiceButton(System.Windows.Controls.Button btn, string text, bool active, bool enabled)
    {
        btn.Content = text;
        btn.Style = (Style)FindResource(active ? "NothingPrimaryButton" : "NothingSecondaryButton");
        btn.MinHeight = 36;
        btn.Padding = new Thickness(12, 6, 12, 6);
        btn.FontSize = 11;
        btn.IsEnabled = enabled;
    }

    private void OpenAccountDialog(AccountProvider provider, Account? existing)
    {
        if (_vm == null) return;
        var owner = Window.GetWindow(this);
        var dlg = new AccountEditorDialog(_vm, provider, existing, prov =>
        {
            var g = new GuideDialog(_vm, prov) { Owner = owner };
            g.ShowDialog();
        })
        { Owner = owner };
        dlg.ShowDialog();
    }

    private void OpenCustomDnsDialog()
    {
        if (_vm == null) return;
        var s = _vm.Strings;
        var dlg = new InputPromptDialog(
            _vm,
            s.Fa ? "DNS سفارشی" : "Custom DNS",
            s.Fa ? "یک یا دو IPv4 معتبر با کاما جدا کنید (مثلاً 1.1.1.1, 8.8.8.8)" : "Enter 1 or 2 valid IPv4 resolvers (e.g. 1.1.1.1, 8.8.8.8)",
            _vm.Settings.CustomDns,
            s.Fa ? "آدرس IPv4 معتبر وارد کنید." : "Enter valid IPv4 address(es).",
            raw => AppSettings.ParseValidIpv4List(raw) != null)
        { Owner = Window.GetWindow(this) };

        if (dlg.ShowDialog() == true)
            _vm.SetDns(DnsPreset.Custom, dlg.ResultValue);
    }

    private void OnEditProxyPort(object sender, RoutedEventArgs e)
    {
        if (_vm == null) return;
        var s = _vm.Strings;
        var dlg = new InputPromptDialog(
            _vm,
            s.ProxyPortLabel,
            s.Fa ? "یک پورت بین 1024 تا 65535 وارد کنید (پیش‌فرض: 10808)" : "Enter a port between 1024 and 65535 (default: 10808)",
            _vm.Settings.ProxyPort.ToString(),
            s.Fa ? "پورت نامعتبر است (1024 تا 65535)." : "Invalid port (1024 - 65535).",
            raw => AppSettings.ParseValidProxyPort(raw) != null)
        { Owner = Window.GetWindow(this) };

        if (dlg.ShowDialog() == true && AppSettings.ParseValidProxyPort(dlg.ResultValue) is int port)
            _vm.SetProxyPort(port);
    }

    private void OnAddTbAccount(object sender, RoutedEventArgs e) => OpenAccountDialog(AccountProvider.TunnelBear, null);
    private void OnAddProtonAccount(object sender, RoutedEventArgs e) => OpenAccountDialog(AccountProvider.Proton, null);
    private void OnSelectVpnMode(object sender, RoutedEventArgs e) => _vm?.SetConnectionMode(ConnectionMode.Vpn);
    private void OnSelectProxyMode(object sender, RoutedEventArgs e) => _vm?.SetConnectionMode(ConnectionMode.Proxy);
    private void OnToggleAutoSystemProxy(object sender, RoutedEventArgs e) => _vm?.SetAutoSystemProxy(AutoSysProxyToggle.IsChecked == true);
    private void OnToggleAdBlock(object sender, RoutedEventArgs e) => _vm?.SetAdBlockEnabled(AdBlockToggle.IsChecked == true);
    private void OnToggleLanBypass(object sender, RoutedEventArgs e) => _vm?.SetLanBypass(LanBypassToggle.IsChecked == true);
    private void OnToggleAutoReconnect(object sender, RoutedEventArgs e) => _vm?.SetAutoReconnect(AutoReconnectToggle.IsChecked == true);
    private void OnToggleDpiBypass(object sender, RoutedEventArgs e) => _vm?.SetDpiBypassEnabled(DpiBypassToggle.IsChecked == true);
    private void OnToggleStartWithWindows(object sender, RoutedEventArgs e) => _vm?.SetStartWithWindows(StartWithWindowsToggle.IsChecked == true);
    private void OnToggleAutoConnectStartup(object sender, RoutedEventArgs e) => _vm?.SetAutoConnectOnStartup(AutoConnectStartupToggle.IsChecked == true);
    private void OnToggleMinimizeToTray(object sender, RoutedEventArgs e) => _vm?.SetMinimizeToTray(MinimizeToTrayToggle.IsChecked == true);
    private void OnInstallServiceClick(object sender, RoutedEventArgs e) { if (_vm != null) _ = _vm.InstallBackgroundServiceAsync(); }
    private void OnResetNetworkClick(object sender, RoutedEventArgs e) { if (_vm != null) _ = _vm.ResetWindowsNetworkAsync(); }
    private void OnThemeDark(object sender, RoutedEventArgs e) => _vm?.SetThemeMode(AppThemeMode.Dark);
    private void OnThemeLight(object sender, RoutedEventArgs e) => _vm?.SetThemeMode(AppThemeMode.Light);
    private void OnThemeSystem(object sender, RoutedEventArgs e) => _vm?.SetThemeMode(AppThemeMode.System);
    private void OnLangFa(object sender, RoutedEventArgs e) => _vm?.SetLanguage(AppLanguage.Fa);
    private void OnLangEn(object sender, RoutedEventArgs e) => _vm?.SetLanguage(AppLanguage.En);
    private void OnOpenLogsClick(object sender, RoutedEventArgs e) { if (_vm != null) _vm.ActiveTab = NavTab.Logs; }

    private void OnOpenWindowsProxyClick(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo("ms-settings:network-proxy") { UseShellExecute = true });
        }
        catch { }
    }

    private void ApplyResponsiveLayout(double w)
    {
        if (w <= 0) return;

        // Hysteresis measured strictly on UserControl outer width prevents any ScrollBar/Margin oscillation loop
        bool twoCol = _settingsTwoCol == true ? w >= 660 : w >= 720;
        if (_settingsTwoCol != twoCol)
        {
            _settingsTwoCol = twoCol;
            if (twoCol)
            {
                AccColLeft.Width = new GridLength(1, GridUnitType.Star);
                AccColGap.Width = new GridLength(16);
                AccColRight.Width = new GridLength(1, GridUnitType.Star);
                AccRowGap.Height = new GridLength(0);
                Grid.SetRow(ProtonSectionPanel, 0);
                Grid.SetColumn(ProtonSectionPanel, 2);
            }
            else
            {
                AccColLeft.Width = new GridLength(1, GridUnitType.Star);
                AccColGap.Width = new GridLength(0);
                AccColRight.Width = new GridLength(0);
                AccRowGap.Height = new GridLength(14);
                Grid.SetRow(ProtonSectionPanel, 2);
                Grid.SetColumn(ProtonSectionPanel, 0);
            }
        }

        int cols = _bypassCols switch
        {
            4 => w >= 660 ? 4 : (w >= 430 ? 2 : 1),
            2 => w >= 710 ? 4 : (w >= 420 ? 2 : 1),
            1 => w >= 710 ? 4 : (w >= 460 ? 2 : 1),
            _ => w >= 680 ? 4 : (w >= 440 ? 2 : 1),
        };
        if (_bypassCols != cols)
        {
            _bypassCols = cols;
            BypassRegionButtons.Columns = cols;
        }
    }
}
