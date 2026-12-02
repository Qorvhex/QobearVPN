using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using QobearVPN.App.ViewModels;
using QobearVPN.Core.Models;

namespace QobearVPN.App.Views;

public partial class ConnectView : System.Windows.Controls.UserControl
{
    private MainViewModel? _vm;
    private readonly DispatcherTimer _stopwatchTimer;
    private Profile? _currentSelectedProfile;

    public ConnectView()
    {
        InitializeComponent();
        _stopwatchTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _stopwatchTimer.Tick += (_, _) => UpdateStopwatch();
    }

    public void Bind(MainViewModel vm)
    {
        _vm = vm;
        ConnectDial.ClickCommand = new RelayCommand(() => vm.HandleDialClick());
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(MainViewModel.Connection) or nameof(MainViewModel.Catalog) or
                nameof(MainViewModel.Settings) or nameof(MainViewModel.ProbingIds) or
                nameof(MainViewModel.ProbeTotal) or nameof(MainViewModel.Strings) or nameof(MainViewModel.IsDarkTheme))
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
        var conn = _vm.Connection;
        var settings = _vm.Settings;
        var catalog = _vm.Catalog;

        FlowDirection = _vm.IsRtl ? System.Windows.FlowDirection.RightToLeft : System.Windows.FlowDirection.LeftToRight;

        ConnectDial.Phase = conn.Phase;
        ConnectDial.RxSpeedBps = conn.RxSpeedBps;
        ConnectDial.TxSpeedBps = conn.TxSpeedBps;
        ConnectDial.IsDarkTheme = _vm.IsDarkTheme;

        StatusText.Text = conn.Phase switch
        {
            ConnectionPhase.Connected => s.TapToDisconnect,
            ConnectionPhase.Connecting or ConnectionPhase.Reconnecting =>
                conn.Detail == "VERIFYING" ? s.VerifyingTunnel : s.TapToCancel,
            ConnectionPhase.Disconnecting => s.Disconnecting,
            ConnectionPhase.Error => s.Fa ? "خطای اتصال" : "ERROR",
            _ => s.TapToConnect,
        };

        var dotBrushKey = conn.Phase switch
        {
            ConnectionPhase.Connected => "StatusConnectedBrush",
            ConnectionPhase.Connecting or ConnectionPhase.Reconnecting or ConnectionPhase.Error => "NothingRedBrush",
            ConnectionPhase.Disconnecting => "StatusWarningBrush",
            _ => "TextSecondaryBrush",
        };
        StatusDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, dotBrushKey);
        StatusPill.SetResourceReference(Border.BorderBrushProperty,
            conn.Phase == ConnectionPhase.Disconnected ? "BorderHairlineBrush" : dotBrushKey);

        if (conn.Phase == ConnectionPhase.Connected && conn.ConnectedAt.HasValue)
        {
            if (!_stopwatchTimer.IsEnabled) _stopwatchTimer.Start();
            StopwatchText.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
        }
        else
        {
            _stopwatchTimer.Stop();
            StopwatchText.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        }
        UpdateStopwatch();

        // Error Banner
        var errText = s.ErrorMessage(conn.Error);
        if (conn.Phase == ConnectionPhase.Error && !string.IsNullOrEmpty(errText))
        {
            ErrorText.Text = errText;
            ErrorBanner.Visibility = Visibility.Visible;
        }
        else
        {
            ErrorBanner.Visibility = Visibility.Collapsed;
        }

        // Telemetry
        if (conn.Phase == ConnectionPhase.Connected || conn.Received > 0)
        {
            TelemetryCard.Visibility = Visibility.Visible;
            DownCaption.Text = $"↓ {s.DownloadLabel}";
            UpCaption.Text = $"↑ {s.UploadLabel}";
            TotalCaption.Text = s.TotalTraffic;
            DownValue.Text = FormattingHelpers.FormatRate(conn.RxSpeedBps);
            UpValue.Text = FormattingHelpers.FormatRate(conn.TxSpeedBps);
            TotalValue.Text = FormattingHelpers.FormatBytes(conn.Received + conn.Sent);

            Sparkline.IsDarkTheme = _vm.IsDarkTheme;
            Sparkline.Samples = conn.History;

            if (!string.IsNullOrWhiteSpace(conn.ExitIp))
            {
                ExitIpRow.Visibility = Visibility.Visible;
                ExitIpCaption.Text = s.ExitIpLabel;
                ExitIpValue.Text = string.IsNullOrEmpty(conn.ExitCountry)
                    ? conn.ExitIp
                    : $"{conn.ExitCountry} · {conn.ExitIp}";
            }
            else
            {
                ExitIpRow.Visibility = Visibility.Collapsed;
            }
        }
        else
        {
            TelemetryCard.Visibility = Visibility.Collapsed;
        }

        // Active Server
        var activeId = conn.ProfileId ?? catalog.SelectedProfileId;
        var selected = catalog.Profiles.FirstOrDefault(p => p.Id == activeId) ?? catalog.Profiles.FirstOrDefault();
        _currentSelectedProfile = selected;
        var place = selected != null ? CountryGeoMapper.Resolve(selected) : null;

        bool showingAuto = settings.AutoFastestSelected;
        bool isAutoProbing = showingAuto && _vm.ProbingIds.Count > 0 && _vm.ProbeTotal > 0;

        ServerFlag.Text = showingAuto && !conn.Active ? "⚡" : (place?.Flag ?? "🌐");
        ServerSubLabel.Text = showingAuto && !conn.Active ? s.AutoConnectCardTitle : s.ActiveServer;
        ServerHeadline.Text = isAutoProbing
            ? s.ProbingNow
            : (showingAuto && conn.Active && place != null
                ? $"{place.LocalizedName(s.Fa)} · {s.AutoConnectCardTitle}"
                : (showingAuto ? s.AutoConnectCardTitle : (place?.LocalizedName(s.Fa) ?? selected?.Name ?? "QobearVPN")));

        SwitchServerBtn.Content = s.ChangeServer;

        if (selected != null && (!showingAuto || conn.Active))
        {
            PingSingleBtn.Visibility = Visibility.Visible;
            bool isProbing = _vm.ProbingIds.Contains(selected.Id);
            PingSingleBtn.IsEnabled = !isProbing;
            PingSingleBtn.Content = isProbing
                ? "..."
                : (selected.Probe?.Millis is long ms ? $"{ms}ms" : s.TapToPing);
        }
        else
        {
            PingSingleBtn.Visibility = Visibility.Collapsed;
        }

        if (isAutoProbing && _vm.ProbeTotal > 0)
        {
            AutoProbeProgress.Visibility = Visibility.Visible;
            AutoProbeProgress.Maximum = _vm.ProbeTotal;
            AutoProbeProgress.Value = Math.Clamp(_vm.ProbeTotal - _vm.ProbingIds.Count, 0, _vm.ProbeTotal);
        }
        else
        {
            AutoProbeProgress.Visibility = Visibility.Collapsed;
        }

        // Network Summary Tiles
        QuickStatusHeader.Text = s.QuickStatusTitle;
        EditNetworkBtn.Content = s.NavSettings;
        ModeTileLabel.Text = s.ConnectionModeLabel;
        ModeTileValue.Text = settings.ConnectionMode == ConnectionMode.Proxy ? s.ModeProxyLabel : s.ModeVpnLabel;
        RegionTileLabel.Text = s.ChooseBypassTitle;
        RegionTileValue.Text = $"{settings.BypassRegion.Flag()} {s.RegionTitle(settings.BypassRegion)}";
        DpiTileLabel.Text = s.DpiBypassLabel;
        DpiTileValue.Text = settings.DpiBypassEnabled ? (s.Fa ? "فعال (ضدسانسور)" : "Enabled") : (s.Fa ? "خاموش" : "Off");
        DnsTileLabel.Text = s.DnsLabel;
        DnsTileValue.Text = settings.AdBlockEnabled ? "ADGUARD (ADBLOCK)" : settings.DnsPreset.ToId().ToUpperInvariant();

        if (settings.ConnectionMode == ConnectionMode.Proxy)
        {
            ProxyBadgeCard.Visibility = Visibility.Visible;
            ProxyBadgeTitle.Text = s.ProxyActiveBadge;
            ProxyBadgeEndpoint.Text = $"SOCKS5 / HTTP · 127.0.0.1:{settings.ProxyPort}";
            ProxyBadgeEndpoint.SetResourceReference(TextBlock.ForegroundProperty,
                conn.Phase == ConnectionPhase.Connected ? "StatusConnectedBrush" : "TextPrimaryBrush");
        }
        else
        {
            ProxyBadgeCard.Visibility = Visibility.Collapsed;
        }
    }

    private void UpdateStopwatch()
    {
        if (_vm == null) return;
        var conn = _vm.Connection;
        if (conn.Phase == ConnectionPhase.Connected && conn.ConnectedAt.HasValue)
        {
            long elapsedSec = Math.Max(0, (DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - conn.ConnectedAt.Value) / 1000L);
            StopwatchText.Text = FormattingHelpers.FormatDuration(elapsedSec);
        }
        else
        {
            StopwatchText.Text = "00:00:00";
        }
    }

    private void OnErrorBannerClick(object sender, MouseButtonEventArgs e)
    {
        if (_vm == null) return;
        var err = _vm.Connection.Error;
        if (err == "CUSTOM_AUTH_FAILED")
        {
            var target = _vm.Catalog.Profiles.FirstOrDefault(p => p.Id == (_vm.Connection.ProfileId ?? _vm.Catalog.SelectedProfileId));
            if (target != null && !target.SelfContained)
                _vm.LaunchProfileConnection(target);
        }
        else if (err is "AUTH_FAILED" or "ACCOUNT_REQUIRED" or "PROTON_AUTH_FAILED" or "PROTON_ACCOUNT_REQUIRED")
        {
            _vm.ActiveTab = NavTab.Settings;
        }
        else
        {
            _vm.ClearError();
        }
    }

    private void OnPingSelectedClick(object sender, RoutedEventArgs e)
    {
        if (_vm != null && _currentSelectedProfile != null)
            _vm.PingSingle(_currentSelectedProfile);
    }

    private void OnOpenServersClick(object sender, RoutedEventArgs e)
    {
        if (_vm != null) _vm.ActiveTab = NavTab.Servers;
    }

    private void OnOpenSettingsClick(object sender, RoutedEventArgs e)
    {
        if (_vm != null) _vm.ActiveTab = NavTab.Settings;
    }
}
