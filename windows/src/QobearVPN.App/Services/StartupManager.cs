using System.Diagnostics;
using Microsoft.Win32;

namespace QobearVPN.App.Services;

public static class StartupManager
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string AppValueName = "QobearVPN";

    public static bool IsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            var val = key?.GetValue(AppValueName) as string;
            return !string.IsNullOrWhiteSpace(val);
        }
        catch
        {
            return false;
        }
    }

    public static bool SetEnabled(bool enabled, bool startMinimized = true)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
            if (key == null) return false;

            if (!enabled)
            {
                key.DeleteValue(AppValueName, throwOnMissingValue: false);
                return true;
            }

            var exePath = Environment.ProcessPath ?? Process.GetCurrentProcess().MainModule?.FileName;
            if (string.IsNullOrWhiteSpace(exePath)) return false;

            var cmd = startMinimized ? $"\"{exePath}\" --minimized" : $"\"{exePath}\"";
            key.SetValue(AppValueName, cmd, RegistryValueKind.String);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
