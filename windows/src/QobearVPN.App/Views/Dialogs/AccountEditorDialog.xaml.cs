using System.Windows;
using QobearVPN.App.Themes;
using QobearVPN.App.ViewModels;
using QobearVPN.Core.Models;

namespace QobearVPN.App.Views.Dialogs;

public partial class AccountEditorDialog : Window
{
    private readonly MainViewModel _vm;
    private readonly AccountProvider _provider;
    private readonly Account? _existing;
    private readonly Action<AccountProvider> _onOpenGuide;
    private bool _passwordVisible;
    private bool _busy;

    public AccountEditorDialog(
        MainViewModel vm,
        AccountProvider provider,
        Account? existing,
        Action<AccountProvider> onOpenGuide)
    {
        InitializeComponent();
        _vm = vm;
        _provider = existing?.Provider ?? provider;
        _existing = existing;
        _onOpenGuide = onOpenGuide;

        var s = vm.Strings;
        FlowDirection = vm.IsRtl ? System.Windows.FlowDirection.RightToLeft : System.Windows.FlowDirection.LeftToRight;
        Title = _provider == AccountProvider.Proton ? s.EnterProtonCredentialsTitle : s.EnterCredentialsTitle;
        TitleText.Text = Title;
        UserLabel.Text = _provider == AccountProvider.Proton ? s.ProtonUsernameLabel : s.UsernameLabel;
        PassLabel.Text = _provider == AccountProvider.Proton ? s.ProtonPasswordLabel : s.PasswordLabel;
        GuideBtn.Content = _provider == AccountProvider.Proton ? s.ProtonGuideButton : s.TbGuideButton;
        CancelBtn.Content = s.CancelAction;
        SaveBtn.Content = s.SaveAction;

        if (existing != null) UserBox.Text = existing.Username;

        UserBox.TextChanged += (_, _) => UpdateButtons();
        PassBox.PasswordChanged += (_, _) => UpdateButtons();
        PassPlainBox.TextChanged += (_, _) => UpdateButtons();
        SourceInitialized += (_, _) => ThemeManager.ApplyDwmTitleBar(this, vm.IsDarkTheme);
        UpdateButtons();
    }

    private string CurrentPassword => _passwordVisible ? PassPlainBox.Text : PassBox.Password;

    private void UpdateButtons()
    {
        bool valid = !string.IsNullOrWhiteSpace(UserBox.Text) && !string.IsNullOrEmpty(CurrentPassword);
        SaveBtn.IsEnabled = !_busy && valid;
        CancelBtn.IsEnabled = !_busy;
        GuideBtn.IsEnabled = !_busy;
        UserBox.IsEnabled = !_busy;
        PassBox.IsEnabled = !_busy;
        PassPlainBox.IsEnabled = !_busy;
    }

    private void OnTogglePasswordVisibility(object sender, RoutedEventArgs e)
    {
        _passwordVisible = !_passwordVisible;
        if (_passwordVisible)
        {
            PassPlainBox.Text = PassBox.Password;
            PassBox.Visibility = Visibility.Collapsed;
            PassPlainBox.Visibility = Visibility.Visible;
        }
        else
        {
            PassBox.Password = PassPlainBox.Text;
            PassPlainBox.Visibility = Visibility.Collapsed;
            PassBox.Visibility = Visibility.Visible;
        }
    }

    private void OnOpenGuideClick(object sender, RoutedEventArgs e) => _onOpenGuide(_provider);
    private void OnCancelClick(object sender, RoutedEventArgs e) => Close();

    private void OnSaveClick(object sender, RoutedEventArgs e) => _ = SubmitAsync();

    private async Task SubmitAsync()
    {
        _busy = true;
        ErrorText.Visibility = Visibility.Collapsed;
        UpdateButtons();

        var err = await _vm.SaveAccountAsync(
            _existing?.Id,
            _provider,
            UserBox.Text.Trim(),
            CurrentPassword,
            verifyOnline: false);

        _busy = false;

        if (err == null)
        {
            DialogResult = true;
            Close();
            return;
        }

        ErrorText.Text = _vm.Strings.BannerText(err);
        ErrorText.Visibility = Visibility.Visible;
        UpdateButtons();
    }
}
