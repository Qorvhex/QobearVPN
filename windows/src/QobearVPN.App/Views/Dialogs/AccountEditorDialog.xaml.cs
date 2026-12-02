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
        VerifyingText.Text = s.VerifyingAccount;
        CancelBtn.Content = s.CancelAction;
        SaveUnverifiedBtn.Content = s.SaveWithoutVerify;
        VerifySaveBtn.Content = s.VerifyAndSave;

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
        VerifySaveBtn.IsEnabled = !_busy && valid;
        SaveUnverifiedBtn.IsEnabled = !_busy && valid;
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

    private void OnVerifyAndSaveClick(object sender, RoutedEventArgs e) => _ = SubmitAsync(verifyOnline: true);
    private void OnSaveUnverifiedClick(object sender, RoutedEventArgs e) => _ = SubmitAsync(verifyOnline: false);

    private async Task SubmitAsync(bool verifyOnline)
    {
        _busy = true;
        ErrorText.Visibility = Visibility.Collapsed;
        VerifyingPanel.Visibility = verifyOnline ? Visibility.Visible : Visibility.Collapsed;
        UpdateButtons();

        var err = await _vm.SaveAccountAsync(
            _existing?.Id,
            _provider,
            UserBox.Text.Trim(),
            CurrentPassword,
            verifyOnline);

        _busy = false;
        VerifyingPanel.Visibility = Visibility.Collapsed;

        if (err == null)
        {
            DialogResult = true;
            Close();
            return;
        }

        var s = _vm.Strings;
        if (err == "VERIFY_AUTH_FAILED")
        {
            ErrorText.Text = s.AccountVerifyInvalid;
            ErrorText.Visibility = Visibility.Visible;
        }
        else if (err.StartsWith("VERIFY_NETWORK:", StringComparison.Ordinal))
        {
            ErrorText.Text = s.AccountVerifyNetworkErr(err["VERIFY_NETWORK:".Length..]);
            ErrorText.Visibility = Visibility.Visible;
            SaveUnverifiedBtn.Visibility = Visibility.Visible;
        }
        else
        {
            ErrorText.Text = s.BannerText(err);
            ErrorText.Visibility = Visibility.Visible;
        }
        UpdateButtons();
    }
}
