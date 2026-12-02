using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using QobearVPN.App.Themes;
using QobearVPN.App.ViewModels;
using QobearVPN.Core.Models;

namespace QobearVPN.App.Views.Dialogs;

public partial class GuideDialog : Window
{
    private readonly string _url;

    public GuideDialog(MainViewModel vm, AccountProvider provider)
    {
        InitializeComponent();
        var s = vm.Strings;
        FlowDirection = vm.IsRtl ? System.Windows.FlowDirection.RightToLeft : System.Windows.FlowDirection.LeftToRight;
        Title = provider == AccountProvider.Proton ? s.ProtonGuideTitle : s.TbGuideTitle;
        TitleText.Text = Title;
        OpenWebBtn.Content = provider == AccountProvider.Proton ? s.OpenProtonDashboard : s.OpenTunnelBearWeb;
        CloseBtn.Content = s.Fa ? "متوجه شدم" : "Got it";
        _url = provider == AccountProvider.Proton
            ? "https://account.protonvpn.com"
            : "https://www.tunnelbear.com/account/signup";

        var steps = provider == AccountProvider.Proton ? s.ProtonGuideSteps : s.TbGuideSteps;
        foreach (var (head, body) in steps)
        {
            var card = new Border
            {
                Margin = new Thickness(0, 0, 0, 8),
                Padding = new Thickness(14, 10, 14, 10),
                CornerRadius = new CornerRadius(14),
                BorderThickness = new Thickness(1),
            };
            card.SetResourceReference(Border.BackgroundProperty, "SurfaceCardBrush");
            card.SetResourceReference(Border.BorderBrushProperty, "BorderHairlineBrush");

            var sp = new StackPanel();
            var hTb = new TextBlock
            {
                Text = head,
                FontWeight = FontWeights.Bold,
                FontSize = 13,
                Margin = new Thickness(0, 0, 0, 4),
                TextWrapping = TextWrapping.Wrap,
            };
            hTb.SetResourceReference(TextBlock.ForegroundProperty, "NothingRedBrush");

            var bTb = new TextBlock
            {
                Text = body,
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
            };
            bTb.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");

            sp.Children.Add(hTb);
            sp.Children.Add(bTb);
            card.Child = sp;
            StepsPanel.Children.Add(card);
        }

        SourceInitialized += (_, _) => ThemeManager.ApplyDwmTitleBar(this, vm.IsDarkTheme);
    }

    private void OnOpenWebClick(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo(_url) { UseShellExecute = true });
        }
        catch { }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}
