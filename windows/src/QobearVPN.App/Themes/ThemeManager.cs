using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Win32;
using QobearVPN.Core.Models;

namespace QobearVPN.App.Themes;

public static class ThemeManager
{
    private const int DwmwaUseImmersiveDarkMode = 20;

    public static bool IsDarkActive(AppThemeMode mode) => mode switch
    {
        AppThemeMode.Dark => true,
        AppThemeMode.Light => false,
        AppThemeMode.System => IsWindowsDarkTheme(),
        _ => true,
    };

    public static void ApplyTheme(AppThemeMode mode, Window? mainWindow = null)
    {
        bool dark = IsDarkActive(mode);
        var app = System.Windows.Application.Current;
        if (app != null)
        {
            var dictUri = new Uri(
                dark ? "Themes/NothingDark.xaml" : "Themes/NothingLight.xaml",
                UriKind.Relative);
            var themeDict = new ResourceDictionary { Source = dictUri };

            var merged = app.Resources.MergedDictionaries;
            // Index 0 = active theme dictionary, Index 1 = SharedStyles
            if (merged.Count > 0) merged[0] = themeDict;
            else merged.Add(themeDict);
        }

        if (mainWindow != null)
        {
            ApplyDwmTitleBar(mainWindow, dark);
        }
    }

    public static void ApplyDwmTitleBar(Window window, bool dark)
    {
        try
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;
            int val = dark ? 1 : 0;
            DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref val, sizeof(int));
        }
        catch
        {
        }
    }

    private static bool IsWindowsDarkTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            var val = key?.GetValue("AppsUseLightTheme");
            return val is int i ? i == 0 : true;
        }
        catch
        {
            return true;
        }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);
}
