using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using QobearVPN.App.ViewModels;
using QobearVPN.Core.Models;
using QobearVPN.Core.Profiles;
using MediaBrush = System.Windows.Media.Brush;
using MediaFontFamily = System.Windows.Media.FontFamily;

namespace QobearVPN.App.Views;

public sealed class ServerRowVm
{
    public required Profile Profile { get; init; }
    public required string Flag { get; init; }
    public required string DisplayName { get; init; }
    public required string ProviderBadge { get; init; }
    public required string StatusText { get; init; }
    public required MediaBrush StatusBrush { get; init; }
    public required MediaFontFamily StatusFont { get; init; }
    public required string PingButtonText { get; init; }
    public required bool CanPing { get; init; }
    public required string FavoriteStarText { get; init; }
    public required MediaBrush FavoriteBrush { get; init; }
    public required MediaBrush BorderBrush { get; init; }
    public required Thickness BorderThickness { get; init; }
    public required Visibility DeleteVisibility { get; init; }
    public required Visibility BatchCheckVisibility { get; init; }
    public required Visibility ActionButtonsVisibility { get; init; }
    public bool IsBatchChecked { get; set; }
}

public partial class ServersView : System.Windows.Controls.UserControl
{
    private MainViewModel? _vm;
    private bool _batchMode;
    private readonly HashSet<string> _selectedCustomIds = new();
    private List<Profile> _visibleCustomProfiles = new();
    private (ConnectionPhase Phase, string? ProfileId)? _lastConnKey;

    public ServersView()
    {
        InitializeComponent();
    }

    public void Bind(MainViewModel vm)
    {
        _vm = vm;
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.Connection))
            {
                var key = (vm.Connection.Phase, vm.Connection.ProfileId);
                if (_lastConnKey == key) return;
                RefreshUi();
            }
            else if (e.PropertyName is nameof(MainViewModel.Catalog) or nameof(MainViewModel.Settings) or
                     nameof(MainViewModel.ProbingIds) or nameof(MainViewModel.ProbeTotal) or
                     nameof(MainViewModel.Strings) or nameof(MainViewModel.IsDarkTheme))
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
        var conn = _vm.Connection;
        _lastConnKey = (conn.Phase, conn.ProfileId);

        FlowDirection = _vm.IsRtl ? System.Windows.FlowDirection.RightToLeft : System.Windows.FlowDirection.LeftToRight;

        TitleText.Text = s.ServersTitle;
        SearchPlaceholder.Text = s.SearchServersHint;
        SearchPlaceholder.Visibility = string.IsNullOrEmpty(SearchBox.Text) ? Visibility.Visible : Visibility.Collapsed;
        ClearSearchBtn.Visibility = string.IsNullOrEmpty(SearchBox.Text) ? Visibility.Collapsed : Visibility.Visible;

        bool isBatchProbing = _vm.ProbingIds.Count > 0 && _vm.ProbeTotal > 0;
        PingAllBtn.Content = isBatchProbing ? s.StopPing : s.PingAll;
        PingAllBtn.Style = (Style)FindResource(isBatchProbing ? "NothingPrimaryButton" : "NothingSecondaryButton");
        ImportBtn.Content = s.ImportOvpn;

        if (isBatchProbing)
        {
            int done = Math.Clamp(_vm.ProbeTotal - _vm.ProbingIds.Count, 0, _vm.ProbeTotal);
            ProbeProgressPanel.Visibility = Visibility.Visible;
            ProbingLabel.Text = s.ProbingNow;
            ProbingCountText.Text = $"{done} / {_vm.ProbeTotal}";
            BatchProbeBar.Maximum = _vm.ProbeTotal;
            BatchProbeBar.Value = done;
        }
        else
        {
            ProbeProgressPanel.Visibility = Visibility.Collapsed;
        }

        ApplyChipStyle(FilterAllBtn, s.FilterAll, settings.LastServerFilter == ServerFilter.All);
        ApplyChipStyle(FilterFavBtn, s.FilterFav, settings.LastServerFilter == ServerFilter.Favorites);
        ApplyChipStyle(FilterTbBtn, s.FilterTunnelBear, settings.LastServerFilter == ServerFilter.TunnelBear);
        ApplyChipStyle(FilterProtonBtn, s.FilterProton, settings.LastServerFilter == ServerFilter.Proton);
        ApplyChipStyle(FilterCustomBtn, s.FilterCustom, settings.LastServerFilter == ServerFilter.Custom);

        ApplyChipStyle(ReachableFilterBtn, s.FilterReachable, settings.OnlyReachable);
        ApplyChipStyle(SortFastestBtn, s.SortPing, settings.SortByFastest);

        bool hasCustom = catalog.Profiles.Any(p => p.IsCustom);
        if (!hasCustom && _batchMode)
        {
            _batchMode = false;
            _selectedCustomIds.Clear();
        }
        BatchSelectBtn.Visibility = hasCustom ? Visibility.Visible : Visibility.Collapsed;
        ApplyChipStyle(BatchSelectBtn, s.BatchSelectAction, _batchMode);

        BatchActionBar.Visibility = _batchMode ? Visibility.Visible : Visibility.Collapsed;
        SelectAllCustomBtn.Content = s.BatchSelectAll;
        DeleteSelectedBtn.Content = $"{s.BatchDeleteAction} ({_selectedCustomIds.Count})";
        DeleteSelectedBtn.IsEnabled = _selectedCustomIds.Count > 0;

        AutoFastestCard.Visibility = _batchMode ? Visibility.Collapsed : Visibility.Visible;
        AutoCardTitle.Text = s.AutoConnectCardTitle;
        bool autoSelected = settings.AutoFastestSelected;
        bool autoConnected = autoSelected && conn.Active;
        AutoCardSub.Text = autoSelected ? s.AutoFastestActiveBadge : s.AutoConnectCardSub;
        AutoCheckIcon.Visibility = autoSelected ? Visibility.Visible : Visibility.Collapsed;
        AutoCheckIcon.SetResourceReference(TextBlock.ForegroundProperty, autoConnected ? "StatusConnectedBrush" : "NothingRedBrush");
        AutoFastestCard.SetResourceReference(Border.BorderBrushProperty,
            autoConnected ? "StatusConnectedBrush" : (autoSelected ? "NothingRedBrush" : "BorderHairlineBrush"));
        AutoFastestCard.BorderThickness = new Thickness(autoSelected || autoConnected ? 1.5 : 1);

        var q = SearchBox.Text.Trim().ToLowerInvariant();
        var mapped = catalog.Profiles.Select(p =>
        {
            var provider = ProfileRuntime.ProviderOf(p);
            var place = CountryGeoMapper.Resolve(p);
            var display = place.LocalizedName(s.Fa);
            var searchKey = $"{place.NameFa}|{place.NameEn}|{p.Name}|{provider.ToId()}|{place.IsoCode}".ToLowerInvariant();
            return (Profile: p, Provider: provider, Place: place, Display: display, SearchKey: searchKey);
        }).Where(x =>
        {
            bool matchesQ = string.IsNullOrEmpty(q) || x.SearchKey.Contains(q);
            bool matchesFilter = settings.LastServerFilter switch
            {
                ServerFilter.All => true,
                ServerFilter.Favorites => x.Profile.Favorite,
                ServerFilter.TunnelBear => x.Provider == ProfileProvider.TunnelBear,
                ServerFilter.Proton => x.Provider == ProfileProvider.Proton,
                ServerFilter.Custom => x.Profile.IsCustom,
                _ => true,
            };
            bool matchesReachable = !settings.OnlyReachable || x.Profile.Probe?.IsReachable == true;
            return matchesQ && matchesFilter && matchesReachable;
        });

        var sorted = settings.SortByFastest
            ? mapped.OrderByDescending(x => x.Profile.Favorite)
                .ThenBy(x => x.Profile.Probe?.Millis ?? long.MaxValue)
                .ThenBy(x => x.Display)
                .ToList()
            : mapped.OrderByDescending(x => x.Profile.Favorite)
                .ThenBy(x => x.Display)
                .ToList();

        _visibleCustomProfiles = sorted.Where(x => x.Profile.IsCustom).Select(x => x.Profile).ToList();
        CountBadge.Text = $"({sorted.Count})";

        var green = (MediaBrush)FindResource("StatusConnectedBrush");
        var amber = (MediaBrush)FindResource("StatusWarningBrush");
        var red = (MediaBrush)FindResource("NothingRedBrush");
        var secondary = (MediaBrush)FindResource("TextSecondaryBrush");
        var hairline = (MediaBrush)FindResource("BorderHairlineBrush");
        var monoFont = (MediaFontFamily)FindResource("SpaceMonoFont");
        var uiFont = (MediaFontFamily)FindResource("VazirmatnFont");

        var rows = sorted.Select(x =>
        {
            var p = x.Profile;
            bool isSelected = !settings.AutoFastestSelected && p.Id == catalog.SelectedProfileId;
            bool isConnectedHere = conn.Active && conn.ProfileId == p.Id;
            bool isProbing = _vm.ProbingIds.Contains(p.Id);
            bool isChecked = _selectedCustomIds.Contains(p.Id);

            var probe = p.Probe;
            string statusText;
            MediaBrush statusBrush;
            if (isProbing)
            {
                statusText = s.ProbingNow;
                statusBrush = amber;
            }
            else if (probe == null)
            {
                statusText = s.NotTested;
                statusBrush = secondary;
            }
            else if (probe.Millis.HasValue)
            {
                statusText = $"{probe.Millis.Value} ms · {Math.Max(1, probe.HealthyHosts.Count)} IP";
                statusBrush = probe.Millis.Value < 300 ? green : (probe.Millis.Value < 600 ? amber : red);
            }
            else if (probe.Error == "FAKE_PING")
            {
                statusText = s.FakePingBlocked;
                statusBrush = red;
            }
            else if (probe.Error == "CONTROL_AUTH")
            {
                statusText = s.ControlAuthUnprobeable;
                statusBrush = secondary;
            }
            else
            {
                statusText = s.BlockedOrTimeout;
                statusBrush = red;
            }

            var borderBrush = (_batchMode && isChecked) ? red : (isConnectedHere ? green : (isSelected ? red : hairline));
            var borderThick = new Thickness(isSelected || isConnectedHere || (_batchMode && isChecked) ? 1.5 : 1);

            return new ServerRowVm
            {
                Profile = p,
                Flag = x.Place.Flag,
                DisplayName = x.Display,
                ProviderBadge = x.Provider switch
                {
                    ProfileProvider.TunnelBear => "TB",
                    ProfileProvider.Proton => "PROTON",
                    _ => "CUSTOM",
                },
                StatusText = statusText,
                StatusBrush = statusBrush,
                StatusFont = probe?.Millis != null ? monoFont : uiFont,
                PingButtonText = isProbing ? "..." : s.PingSingleHint,
                CanPing = !isProbing,
                FavoriteStarText = p.Favorite ? "★" : "☆",
                FavoriteBrush = p.Favorite ? amber : secondary,
                BorderBrush = borderBrush,
                BorderThickness = borderThick,
                DeleteVisibility = !_batchMode && p.IsCustom ? Visibility.Visible : Visibility.Collapsed,
                BatchCheckVisibility = _batchMode && p.IsCustom ? Visibility.Visible : Visibility.Collapsed,
                ActionButtonsVisibility = _batchMode ? Visibility.Collapsed : Visibility.Visible,
                IsBatchChecked = isChecked,
            };
        }).ToList();

        ServersList.ItemsSource = rows;
    }

    private void ApplyChipStyle(System.Windows.Controls.Button btn, string label, bool selected)
    {
        btn.Content = label;
        btn.Style = (Style)FindResource(selected ? "NothingPrimaryButton" : "NothingSecondaryButton");
        btn.MinHeight = 34;
        btn.Padding = new Thickness(12, 5, 12, 5);
        btn.FontSize = 11;
    }

    private void OnSearchChanged(object sender, TextChangedEventArgs e) => RefreshUi();
    private void OnClearSearchClick(object sender, RoutedEventArgs e) => SearchBox.Text = string.Empty;
    private void OnPingAllClick(object sender, RoutedEventArgs e) => _vm?.PingAll();

    private void OnImportClick(object sender, RoutedEventArgs e)
    {
        if (_vm == null) return;
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = _vm.Strings.ImportOvpn,
            Multiselect = true,
            Filter = "OpenVPN Profiles (*.ovpn;*.ovpn.txt;*.zip)|*.ovpn;*.ovpn.txt;*.zip|All Files (*.*)|*.*",
        };
        if (dlg.ShowDialog() == true && dlg.FileNames.Length > 0)
            _vm.ImportFiles(dlg.FileNames);
    }

    private void OnToggleReachable(object sender, RoutedEventArgs e)
    {
        if (_vm != null) _vm.SetOnlyReachable(!_vm.Settings.OnlyReachable);
    }

    private void OnToggleSortFastest(object sender, RoutedEventArgs e)
    {
        if (_vm != null) _vm.SetSortByFastest(!_vm.Settings.SortByFastest);
    }

    private void OnFilterAll(object sender, RoutedEventArgs e) => _vm?.SetLastServerFilter(ServerFilter.All);
    private void OnFilterFav(object sender, RoutedEventArgs e) => _vm?.SetLastServerFilter(ServerFilter.Favorites);
    private void OnFilterTb(object sender, RoutedEventArgs e) => _vm?.SetLastServerFilter(ServerFilter.TunnelBear);
    private void OnFilterProton(object sender, RoutedEventArgs e) => _vm?.SetLastServerFilter(ServerFilter.Proton);
    private void OnFilterCustom(object sender, RoutedEventArgs e) => _vm?.SetLastServerFilter(ServerFilter.Custom);

    private void OnToggleBatchMode(object sender, RoutedEventArgs e)
    {
        _batchMode = !_batchMode;
        _selectedCustomIds.Clear();
        if (_batchMode && _vm != null && _vm.Settings.LastServerFilter != ServerFilter.Custom)
            _vm.SetLastServerFilter(ServerFilter.Custom);
        RefreshUi();
    }

    private void OnCancelBatchMode(object sender, RoutedEventArgs e)
    {
        _batchMode = false;
        _selectedCustomIds.Clear();
        RefreshUi();
    }

    private void OnBatchSelectAll(object sender, RoutedEventArgs e)
    {
        var visibleIds = _visibleCustomProfiles.Select(p => p.Id).ToHashSet();
        if (visibleIds.Count > 0 && visibleIds.IsSubsetOf(_selectedCustomIds))
            _selectedCustomIds.Clear();
        else
            foreach (var id in visibleIds) _selectedCustomIds.Add(id);
        RefreshUi();
    }

    private void OnBatchDeleteClick(object sender, RoutedEventArgs e)
    {
        if (_vm == null || _selectedCustomIds.Count == 0) return;
        _vm.RemoveCustomProfiles(_selectedCustomIds.ToHashSet());
        _selectedCustomIds.Clear();
        _batchMode = false;
        RefreshUi();
    }

    private void OnAutoBestClick(object sender, MouseButtonEventArgs e) =>
        _vm?.ConnectAutoBest(switchToConnectTab: true);

    private void OnRowCardClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is System.Windows.Controls.Button or System.Windows.Controls.CheckBox) return;
        if (sender is FrameworkElement { DataContext: ServerRowVm row } && _vm != null)
        {
            if (_batchMode && row.Profile.IsCustom)
            {
                if (!_selectedCustomIds.Add(row.Profile.Id))
                    _selectedCustomIds.Remove(row.Profile.Id);
                RefreshUi();
            }
            else if (!_batchMode)
            {
                _vm.LaunchProfileConnection(row.Profile, switchToConnectTab: true);
            }
        }
    }

    private void OnListDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (!_batchMode && ServersList.SelectedItem is ServerRowVm row)
            _vm?.LaunchProfileConnection(row.Profile, switchToConnectTab: true);
    }

    private void OnBatchItemCheckboxClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ServerRowVm row })
        {
            if (row.IsBatchChecked) _selectedCustomIds.Add(row.Profile.Id);
            else _selectedCustomIds.Remove(row.Profile.Id);
            RefreshUi();
        }
    }

    private void OnSinglePingClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ServerRowVm row })
            _vm?.PingSingle(row.Profile);
    }

    private void OnFavoriteClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ServerRowVm row })
            _vm?.ToggleFavorite(row.Profile.Id);
    }

    private void OnDeleteCustomClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ServerRowVm row })
            _vm?.RemoveCustomProfiles(new HashSet<string> { row.Profile.Id });
    }
}
