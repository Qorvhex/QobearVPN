using System.Diagnostics;
using System.IO;
using System.ServiceProcess;
using QobearVPN.Core.Ipc;

namespace QobearVPN.App.Services;

public static class ServiceInstaller
{
    public static bool IsServiceInstalled()
    {
        try
        {
            return ServiceController.GetServices().Any(s =>
                string.Equals(s.ServiceName, PipeConstants.ServiceName, StringComparison.OrdinalIgnoreCase));
        }
        catch
        {
            return false;
        }
    }

    public static bool IsServiceRunning()
    {
        try
        {
            using var sc = ServiceController.GetServices().FirstOrDefault(s =>
                string.Equals(s.ServiceName, PipeConstants.ServiceName, StringComparison.OrdinalIgnoreCase));
            return sc?.Status == ServiceControllerStatus.Running;
        }
        catch
        {
            return false;
        }
    }

    public static string? FindServiceExecutable()
    {
        var baseDir = AppContext.BaseDirectory;
        var candidates = new[]
        {
            Path.Combine(baseDir, "QobearVPN.Service.exe"),
            Path.Combine(baseDir, "..", "QobearVPN.Service", "QobearVPN.Service.exe"),
        };
        return candidates.Select(Path.GetFullPath).FirstOrDefault(File.Exists);
    }

    public static async Task<bool> InstallAndStartServiceElevatedAsync()
    {
        var svcExe = FindServiceExecutable();
        if (svcExe == null) return false;

        var binPath = $"\\\"{svcExe}\\\"";
        var script = $"sc.exe create {PipeConstants.ServiceName} binPath= \"{svcExe}\" start= auto DisplayName= \"QobearVPN Tunnel Service\" & " +
                     $"sc.exe description {PipeConstants.ServiceName} \"Manages OpenVPN 3 Wintun tunnel, routes, and DNS leak protection for QobearVPN.\" & " +
                     $"sc.exe start {PipeConstants.ServiceName}";
        try
        {
            var psi = new ProcessStartInfo("cmd.exe", $"/c {script}")
            {
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden,
            };
            using var proc = Process.Start(psi);
            if (proc == null) return false;
            await proc.WaitForExitAsync().ConfigureAwait(false);
            await Task.Delay(700).ConfigureAwait(false);
            return IsServiceRunning();
        }
        catch
        {
            return false;
        }
    }

    public static async Task<bool> StartServiceElevatedAsync()
    {
        try
        {
            var psi = new ProcessStartInfo("sc.exe", $"start {PipeConstants.ServiceName}")
            {
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden,
            };
            using var proc = Process.Start(psi);
            if (proc == null) return false;
            await proc.WaitForExitAsync().ConfigureAwait(false);
            await Task.Delay(500).ConfigureAwait(false);
            return IsServiceRunning();
        }
        catch
        {
            return false;
        }
    }
}
