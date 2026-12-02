using System.IO;
using System.Windows;
using System.Windows.Controls;
using QobearVPN.App.ViewModels;
using QobearVPN.Core.Storage;
using MediaBrush = System.Windows.Media.Brush;

namespace QobearVPN.App.Views;

public sealed record LogRowVm(string Header, string Message, MediaBrush HeaderBrush, MediaBrush BorderBrush);

public partial class LogsView : System.Windows.Controls.UserControl
{
    private MainViewModel? _vm;
    private bool _errorsOnly;

    public LogsView()
    {
        InitializeComponent();
    }

    public void Bind(MainViewModel vm)
    {
        _vm = vm;
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(MainViewModel.Logs) or nameof(MainViewModel.Strings) or nameof(MainViewModel.IsDarkTheme))
                RefreshUi();
        };
        RefreshUi();
    }

    private void RefreshUi()
    {
        if (_vm == null) return;
        var s = _vm.Strings;
        FlowDirection = _vm.IsRtl ? System.Windows.FlowDirection.RightToLeft : System.Windows.FlowDirection.LeftToRight;

        TitleText.Text = s.ViewLogs;
        FilterPlaceholder.Text = s.Fa ? "جستجو در گزارش‌ها..." : "Filter logs...";
        FilterPlaceholder.Visibility = string.IsNullOrEmpty(FilterBox.Text) ? Visibility.Visible : Visibility.Collapsed;

        ErrorsOnlyBtn.Content = s.Fa ? "فقط خطاها" : "Errors Only";
        ErrorsOnlyBtn.Style = (Style)FindResource(_errorsOnly ? "NothingPrimaryButton" : "NothingSecondaryButton");
        ErrorsOnlyBtn.MinHeight = 36;
        CopyBtn.Content = s.Fa ? "کپی" : "Copy";
        ExportBtn.Content = s.Fa ? "ذخیره .log" : "Export .log";
        ClearBtn.Content = s.ClearLogs;

        bool hasLogs = _vm.Logs.Count > 0;
        CopyBtn.IsEnabled = hasLogs;
        ExportBtn.IsEnabled = hasLogs;
        ClearBtn.IsEnabled = hasLogs;

        var red = (MediaBrush)FindResource("NothingRedBrush");
        var secondary = (MediaBrush)FindResource("TextSecondaryBrush");
        var hairline = (MediaBrush)FindResource("BorderHairlineBrush");
        var q = FilterBox.Text.Trim();

        var filtered = _vm.Logs
            .Where(l => (!_errorsOnly || l.IsError) &&
                        (string.IsNullOrEmpty(q) ||
                         l.Tag.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                         l.Message.Contains(q, StringComparison.OrdinalIgnoreCase)))
            .Reverse()
            .Select(l => new LogRowVm(
                Header: $"{l.Timestamp} · {l.Tag}",
                Message: l.Message,
                HeaderBrush: l.IsError ? red : secondary,
                BorderBrush: l.IsError ? red : hairline))
            .ToList();

        LogsList.ItemsSource = filtered;
    }

    private void OnFilterChanged(object sender, TextChangedEventArgs e) => RefreshUi();

    private void OnToggleErrorsOnly(object sender, RoutedEventArgs e)
    {
        _errorsOnly = !_errorsOnly;
        RefreshUi();
    }

    private void OnCopyClick(object sender, RoutedEventArgs e)
    {
        if (_vm == null || _vm.Logs.Count == 0) return;
        var text = string.Join('\n', _vm.Logs.Select(l => $"[{l.Timestamp}] {l.Tag}: {l.Message}"));
        System.Windows.Clipboard.SetText(text);
        _vm.ShowBanner("COPIED");
    }

    private void OnExportClick(object sender, RoutedEventArgs e)
    {
        if (_vm == null || _vm.Logs.Count == 0) return;
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Title = _vm.Strings.ViewLogs,
            FileName = $"qobearvpn-{DateTime.Now:yyyyMMdd-HHmmss}.log",
            Filter = "Log files (*.log;*.txt)|*.log;*.txt",
        };
        if (dlg.ShowDialog() == true)
        {
            var text = string.Join(Environment.NewLine, _vm.Logs.Select(l => $"[{l.Timestamp}] {l.Tag}: {l.Message}"));
            File.WriteAllText(dlg.FileName, text);
        }
    }

    private void OnClearClick(object sender, RoutedEventArgs e) => ConnectionLogStore.Clear();
}
