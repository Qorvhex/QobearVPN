using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using QobearVPN.App.ViewModels;
using QobearVPN.Core.Geo;
using QobearVPN.Core.Models;

namespace QobearVPN.App.Views;

public sealed record SplitRuleRow(string Rule, string KindTag);

public partial class SplitTunnelView : System.Windows.Controls.UserControl
{
    private MainViewModel? _vm;
    private SplitTunnelMode _draftMode = SplitTunnelMode.All;
    private HashSet<string> _draftRules = new(StringComparer.OrdinalIgnoreCase);

    public SplitTunnelView()
    {
        InitializeComponent();
    }

    public void Bind(MainViewModel vm)
    {
        _vm = vm;
        _draftMode = vm.SplitConfig.Mode;
        _draftRules = new HashSet<string>(vm.SplitConfig.EffectiveRules, StringComparer.OrdinalIgnoreCase);
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.SplitConfig))
            {
                _draftMode = vm.SplitConfig.Mode;
                _draftRules = new HashSet<string>(vm.SplitConfig.EffectiveRules, StringComparer.OrdinalIgnoreCase);
                RefreshUi();
            }
            else if (e.PropertyName is nameof(MainViewModel.Connection) or nameof(MainViewModel.Strings))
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
        FlowDirection = _vm.IsRtl ? System.Windows.FlowDirection.RightToLeft : System.Windows.FlowDirection.LeftToRight;

        TitleText.Text = s.SplitTitle;
        ApplyModeButton(ModeAllBtn, s.SplitAll, _draftMode == SplitTunnelMode.All);
        ApplyModeButton(ModeIncludeBtn, s.SplitInclude, _draftMode == SplitTunnelMode.Include);
        ApplyModeButton(ModeExcludeBtn, s.SplitExclude, _draftMode == SplitTunnelMode.Exclude);

        ModeDescText.Text = _draftMode switch
        {
            SplitTunnelMode.All => s.Fa
                ? "تمام ترافیک ویندوز از تانل VPN عبور می‌کند (به‌جز کشور Geo-Bypass انتخاب‌شده)."
                : "All Windows traffic routes through the VPN tunnel (excluding Geo-Bypass).",
            SplitTunnelMode.Include => s.Fa
                ? "تنها IP، رنج CIDR یا دامنه‌های زیر از VPN عبور می‌کنند."
                : "Only the listed IPs, CIDRs, or domains route through VPN.",
            _ => s.Fa
                ? "IP، رنج CIDR و دامنه‌های زیر مستقیم (بدون VPN) عبور می‌کنند."
                : "Listed IPs, CIDRs, and domains bypass the VPN directly.",
        };

        bool pending = _draftMode != _vm.SplitConfig.Mode || !_draftRules.SetEquals(_vm.SplitConfig.EffectiveRules);
        SaveBtn.Visibility = pending ? Visibility.Visible : Visibility.Collapsed;
        SaveBtn.Content = _vm.Connection.Active ? s.SplitSaveReconnect : s.SplitSave;

        bool showEditor = _draftMode != SplitTunnelMode.All;
        EditorPanel.Visibility = showEditor ? Visibility.Visible : Visibility.Collapsed;
        RulesHost.Visibility = showEditor ? Visibility.Visible : Visibility.Collapsed;
        if (!showEditor) return;

        RulePlaceholder.Text = s.Fa ? "مثال: 185.143.232.0/22 یا *.ir" : "e.g. 185.143.232.0/22 or *.ir";
        RulePlaceholder.Visibility = string.IsNullOrEmpty(RuleBox.Text) ? Visibility.Visible : Visibility.Collapsed;
        AddRuleBtn.Content = s.Fa ? "افزودن قانون" : "Add Rule";

        PresetsPanel.Children.Clear();
        var presets = new[]
        {
            ("*.ir", s.Fa ? "دامنه‌های .ir" : ".ir domains"),
            ("192.168.0.0/16", "LAN 192.168.0.0/16"),
            ("1.1.1.0/24", "Cloudflare 1.1.1.0/24"),
            ("8.8.8.0/24", "Google DNS 8.8.8.0/24"),
        };
        foreach (var (val, label) in presets)
        {
            bool added = _draftRules.Contains(val);
            var btn = new System.Windows.Controls.Button
            {
                Content = $"+ {label}",
                Style = (Style)FindResource("NothingSecondaryButton"),
                MinHeight = 32,
                Padding = new Thickness(12, 4, 12, 4),
                Margin = new Thickness(0, 0, 8, 6),
                IsEnabled = !added,
            };
            var captured = val;
            btn.Click += (_, _) =>
            {
                _draftRules.Add(captured);
                RefreshUi();
            };
            PresetsPanel.Children.Add(btn);
        }

        if (_draftRules.Count == 0)
        {
            EmptyCard.Visibility = Visibility.Visible;
            RulesList.Visibility = Visibility.Collapsed;
            EmptyRulesText.Text = s.Fa
                ? "هنوز قانونی ثبت نشده است. IP، رنج CIDR یا دامنه اضافه کنید."
                : "No rules configured yet. Add an IP, CIDR block, or domain above.";
        }
        else
        {
            EmptyCard.Visibility = Visibility.Collapsed;
            RulesList.Visibility = Visibility.Visible;
            RulesList.ItemsSource = _draftRules
                .OrderBy(r => r, StringComparer.Ordinal)
                .Select(r => new SplitRuleRow(r, CidrPrefix.Parse(r) != null ? "CIDR/IP" : "DOMAIN"))
                .ToList();
        }
    }

    private void ApplyModeButton(System.Windows.Controls.Button btn, string label, bool active)
    {
        btn.Content = label;
        btn.Style = (Style)FindResource(active ? "NothingPrimaryButton" : "NothingSecondaryButton");
        btn.MinHeight = 36;
        btn.BorderThickness = new Thickness(0);
    }

    private void AddRuleFromInput()
    {
        var raw = RuleBox.Text.Trim().ToLowerInvariant();
        bool validCidr = CidrPrefix.Parse(raw) != null;
        bool validDomain = !raw.Contains(' ') && raw.Contains('.') && raw.Length is >= 3 and <= 253;
        if (!validCidr && !validDomain)
        {
            RuleErrorText.Text = _vm?.Strings.Fa == true
                ? "فرمت نامعتبر است. یک IP/CIDR یا دامنه معتبر وارد کنید."
                : "Invalid format. Enter a valid IP/CIDR or domain.";
            RuleErrorText.Visibility = Visibility.Visible;
            return;
        }
        RuleErrorText.Visibility = Visibility.Collapsed;
        _draftRules.Add(raw);
        RuleBox.Text = string.Empty;
        RefreshUi();
    }

    private void OnModeAll(object sender, RoutedEventArgs e) { _draftMode = SplitTunnelMode.All; RefreshUi(); }
    private void OnModeInclude(object sender, RoutedEventArgs e) { _draftMode = SplitTunnelMode.Include; RefreshUi(); }
    private void OnModeExclude(object sender, RoutedEventArgs e) { _draftMode = SplitTunnelMode.Exclude; RefreshUi(); }

    private void OnRuleTextChanged(object sender, TextChangedEventArgs e)
    {
        RulePlaceholder.Visibility = string.IsNullOrEmpty(RuleBox.Text) ? Visibility.Visible : Visibility.Collapsed;
        RuleErrorText.Visibility = Visibility.Collapsed;
    }

    private void OnRuleBoxKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            AddRuleFromInput();
            e.Handled = true;
        }
    }

    private void OnAddRuleClick(object sender, RoutedEventArgs e) => AddRuleFromInput();

    private void OnDeleteRuleClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: SplitRuleRow row })
        {
            _draftRules.Remove(row.Rule);
            RefreshUi();
        }
    }

    private void OnSaveClick(object sender, RoutedEventArgs e)
    {
        if (_vm != null) _ = _vm.ApplySplitTunnelConfigAsync(_draftMode, _draftRules);
    }
}
