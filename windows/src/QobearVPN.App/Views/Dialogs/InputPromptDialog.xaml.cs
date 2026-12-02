using System.Windows;
using QobearVPN.App.Themes;
using QobearVPN.App.ViewModels;

namespace QobearVPN.App.Views.Dialogs;

public partial class InputPromptDialog : Window
{
    private readonly Func<string, bool> _validator;

    public string ResultValue { get; private set; } = string.Empty;

    public InputPromptDialog(
        MainViewModel vm,
        string title,
        string hint,
        string initialValue,
        string errorMessage,
        Func<string, bool> validator)
    {
        InitializeComponent();
        _validator = validator;

        FlowDirection = vm.IsRtl ? System.Windows.FlowDirection.RightToLeft : System.Windows.FlowDirection.LeftToRight;
        Title = title;
        TitleText.Text = title;
        HintText.Text = hint;
        InputBox.Text = initialValue;
        ErrorText.Text = errorMessage;
        CancelBtn.Content = vm.Strings.CancelAction;
        SaveBtn.Content = vm.Strings.Fa ? "ذخیره" : "Save";

        InputBox.TextChanged += (_, _) => ValidateLive();
        SourceInitialized += (_, _) => ThemeManager.ApplyDwmTitleBar(this, vm.IsDarkTheme);
        ValidateLive();
    }

    private void ValidateLive()
    {
        bool ok = _validator(InputBox.Text);
        SaveBtn.IsEnabled = ok;
        ErrorText.Visibility = !ok && !string.IsNullOrWhiteSpace(InputBox.Text) ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnCancel(object sender, RoutedEventArgs e) => Close();

    private void OnSave(object sender, RoutedEventArgs e)
    {
        ResultValue = InputBox.Text.Trim();
        DialogResult = true;
        Close();
    }
}
