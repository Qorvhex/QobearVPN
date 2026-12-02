using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using QobearVPN.App.ViewModels;
using QobearVPN.Core.Models;

namespace QobearVPN.App.Views;

public partial class OnboardingView : System.Windows.Controls.UserControl
{
    private MainViewModel? _vm;
    private BypassRegion _selectedRegion = BypassRegion.Iran;

    public OnboardingView()
    {
        InitializeComponent();
    }

    public void Bind(MainViewModel vm)
    {
        _vm = vm;
        _selectedRegion = vm.Settings.BypassRegion;
        DpiToggle.IsChecked = vm.Settings.DpiBypassEnabled;
        _vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(MainViewModel.Settings) or nameof(MainViewModel.Strings))
                RefreshTexts();
        };
        RefreshTexts();
    }

    private void RefreshTexts()
    {
        if (_vm == null) return;
        var s = _vm.Strings;
        FlowDirection = _vm.IsRtl ? System.Windows.FlowDirection.RightToLeft : System.Windows.FlowDirection.LeftToRight;

        WelcomeTitle.Text = s.OnboardWelcomeTitle;
        WelcomeSub.Text = s.OnboardWelcomeSub;
        LangHeader.Text = s.LanguageLabel;
        BypassHeader.Text = s.ChooseBypassTitle;
        BypassSub.Text = s.ChooseBypassSub;
        DpiTitle.Text = s.DpiBypassLabel;
        DpiSub.Text = s.DpiBypassSub;
        ContinueBtn.Content = s.Next;

        LangFaBtn.Style = (Style)FindResource(_vm.Settings.Language == AppLanguage.Fa ? "NothingPrimaryButton" : "NothingSecondaryButton");
        LangEnBtn.Style = (Style)FindResource(_vm.Settings.Language == AppLanguage.En ? "NothingPrimaryButton" : "NothingSecondaryButton");

        RebuildRegionCards();
    }

    private void RebuildRegionCards()
    {
        if (_vm == null) return;
        var s = _vm.Strings;
        RegionGrid.Children.Clear();

        foreach (var r in Enum.GetValues<BypassRegion>())
        {
            bool selected = r == _selectedRegion;
            var card = new Border
            {
                Margin = new Thickness(4),
                Padding = new Thickness(14),
                CornerRadius = new CornerRadius(16),
                BorderThickness = new Thickness(selected ? 1.5 : 1),
                Cursor = System.Windows.Input.Cursors.Hand,
            };
            card.SetResourceReference(Border.BackgroundProperty, selected ? "SurfaceElevatedBrush" : "SurfaceCardBrush");
            card.SetResourceReference(Border.BorderBrushProperty, selected ? "NothingRedBrush" : "BorderHairlineBrush");

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var flagTb = new TextBlock
            {
                Text = r.Flag(),
                FontSize = 24,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 10, 0),
            };
            Grid.SetColumn(flagTb, 0);

            var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var titleTb = new TextBlock { Text = s.RegionTitle(r), FontSize = 14, FontWeight = FontWeights.Bold };
            titleTb.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
            var descTb = new TextBlock { Text = s.RegionDesc(r), FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };
            descTb.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
            sp.Children.Add(titleTb);
            sp.Children.Add(descTb);
            Grid.SetColumn(sp, 1);

            grid.Children.Add(flagTb);
            grid.Children.Add(sp);
            card.Child = grid;

            var captured = r;
            card.MouseLeftButtonUp += (_, _) =>
            {
                _selectedRegion = captured;
                RebuildRegionCards();
            };
            RegionGrid.Children.Add(card);
        }
    }

    private void OnLangFaClick(object sender, RoutedEventArgs e) => _vm?.SetLanguage(AppLanguage.Fa);
    private void OnLangEnClick(object sender, RoutedEventArgs e) => _vm?.SetLanguage(AppLanguage.En);

    private void OnDpiCardClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is CheckBox) return;
        DpiToggle.IsChecked = !(DpiToggle.IsChecked == true);
    }

    private void OnContinueClick(object sender, RoutedEventArgs e)
    {
        if (_vm == null) return;
        _vm.CompleteOnboarding(_selectedRegion, DpiToggle.IsChecked == true, _vm.Settings.Language);
    }
}
