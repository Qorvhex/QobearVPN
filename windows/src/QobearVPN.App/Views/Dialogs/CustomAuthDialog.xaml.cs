using System.Windows;
using QobearVPN.App.Themes;
using QobearVPN.App.ViewModels;
using QobearVPN.Core.Models;

namespace QobearVPN.App.Views.Dialogs;

public partial class CustomAuthDialog : Window
{
    private readonly MainViewModel _vm;
    private readonly Profile _profile;

    public CustomAuthDialog(MainViewModel vm, Profile profile)
    {
        InitializeComponent();
        _vm = vm;
        _profile = profile;

        var s = vm.Strings;
        FlowDirection = vm.IsRtl ? System.Windows.FlowDirection.RightToLeft : System.Windows.FlowDirection.LeftToRight;
        Title = s.CustomAuthTitle;
        TitleText.Text = $"{s.CustomAuthTitle} · {profile.Name}";
        SubtitleText.Text = s.CustomAuthSub;
        UserLabel.Text = s.CustomUsernameLabel;
        PassLabel.Text = s.PasswordLabel;
        SaveCredsLabel.Text = s.SavePasswordLabel;
        CancelBtn.Content = s.CancelAction;
        ConnectBtn.Content = s.ConnectAction;

        UserBox.TextChanged += (_, _) => UpdateValid();
        PassBox.PasswordChanged += (_, _) => UpdateValid();
        SourceInitialized += (_, _) => ThemeManager.ApplyDwmTitleBar(this, vm.IsDarkTheme);
        UpdateValid();
    }

    private void UpdateValid()
    {
        ConnectBtn.IsEnabled = !string.IsNullOrWhiteSpace(UserBox.Text) && !string.IsNullOrEmpty(PassBox.Password);
    }

    private void OnCancel(object sender, RoutedEventArgs e) => Close();

    private void OnConnect(object sender, RoutedEventArgs e)
    {
        var user = UserBox.Text.Trim();
        var pass = PassBox.Password;
        if (SaveCredsCheck.IsChecked == true)
        {
            _vm.SaveCustomProfileCredentials(_profile.Id, user, pass, () =>
            {
                _ = _vm.ConnectProfileAsync(_profile);
                _vm.ActiveTab = NavTab.Connect;
            });
        }
        else
        {
            _vm.SetTransientProfileCredentials(_profile.Id, user, pass);
            _ = _vm.ConnectProfileAsync(_profile);
            _vm.ActiveTab = NavTab.Connect;
        }
        DialogResult = true;
        Close();
    }
}
