using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32;
using QobearVPN.Core.Ipc;
using QobearVPN.Core.Models;
using QobearVPN.Core.Storage;

namespace QobearVPN.App.Services;

public sealed class PipeClientManager : IDisposable
{
    private const string Tag = "PipeClient";
    private const string InternetSettingsPath = @"Software\Microsoft\Windows\CurrentVersion\Internet Settings";

    private readonly string _proxyRecoveryPath = Path.Combine(AppPaths.DataDir(), "user_proxy_recovery.json");
    private readonly SemaphoreSlim _connectGate = new(1, 1);
    private readonly CancellationTokenSource _disposeCts = new();

    private NamedPipeClientStream? _pipe;
    private StreamWriter? _writer;
    private Task? _readTask;
    private Process? _helperProcess;
    private string _activePipeName = PipeConstants.ServicePipeName;
    private bool _usingHelper;

    public event Action<OpenVpnConnection>? ConnectionUpdated;
    public event Action<bool, string>? AccountAuthReported;

    public PipeClientManager()
    {
        RecoverUserProxyIfDirty();
    }

    public static bool IsCurrentProcessElevated()
    {
        try
        {
            using var id = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    public async Task<bool> EnsureConnectedAsync(bool allowElevatedHelperPrompt, CancellationToken ct = default)
    {
        await _connectGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_pipe is { IsConnected: true } && _writer != null)
                return true;

            // 1. Try installed Windows Service pipe first
            if (await TryConnectPipeAsync(PipeConstants.ServicePipeName, 800, ct).ConfigureAwait(false))
            {
                _usingHelper = false;
                return true;
            }

            // 2. If service is installed but stopped, start it
            if (ServiceInstaller.IsServiceInstalled() && !ServiceInstaller.IsServiceRunning())
            {
                if (allowElevatedHelperPrompt &&
                    await ServiceInstaller.StartServiceElevatedAsync().ConfigureAwait(false) &&
                    await TryConnectPipeAsync(PipeConstants.ServicePipeName, 2_500, ct).ConfigureAwait(false))
                {
                    _usingHelper = false;
                    return true;
                }
            }

            // 3. Portable fallback: launch elevated helper once on demand
            if (!allowElevatedHelperPrompt) return false;

            var svcExe = ServiceInstaller.FindServiceExecutable();
            if (svcExe == null)
            {
                ConnectionLogStore.Append(Tag, "Missing QobearVPN.Service.exe", isError: true);
                return false;
            }

            var helperPipe = $"QobearVPN.Helper.{Environment.ProcessId}.{Guid.NewGuid():N}";
            var args = $"--elevated-helper --parent-pid {Environment.ProcessId} --pipe {helperPipe}";

            try
            {
                var psi = new ProcessStartInfo(svcExe, args)
                {
                    UseShellExecute = true,
                    Verb = IsCurrentProcessElevated() ? string.Empty : "runas",
                    WindowStyle = ProcessWindowStyle.Hidden,
                    CreateNoWindow = true,
                };
                _helperProcess = Process.Start(psi);
                if (_helperProcess == null) return false;
            }
            catch (Exception ex)
            {
                ConnectionLogStore.Append(Tag, $"Elevation cancelled or failed: {ex.Message}", isError: true);
                return false;
            }

            for (int i = 0; i < 20; i++)
            {
                if (ct.IsCancellationRequested || _helperProcess.HasExited) break;
                if (await TryConnectPipeAsync(helperPipe, 300, ct).ConfigureAwait(false))
                {
                    _usingHelper = true;
                    return true;
                }
                await Task.Delay(200, ct).ConfigureAwait(false);
            }

            return false;
        }
        finally
        {
            _connectGate.Release();
        }
    }

    private async Task<bool> TryConnectPipeAsync(string pipeName, int timeoutMs, CancellationToken ct)
    {
        NamedPipeClientStream? client = null;
        try
        {
            client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            await client.ConnectAsync(timeoutMs, ct).ConfigureAwait(false);
            CleanupPipeOnly();
            _pipe = client;
            _activePipeName = pipeName;
            _writer = new StreamWriter(client, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
            _readTask = Task.Run(() => ReadLoopAsync(client));
            return true;
        }
        catch
        {
            client?.Dispose();
            return false;
        }
    }

    public async Task<bool> SendConnectAsync(PipeConnectCommand cmd, CancellationToken ct = default)
    {
        if (!await EnsureConnectedAsync(allowElevatedHelperPrompt: true, ct).ConfigureAwait(false))
            return false;
        return await SendRequestAsync(new PipeRequest("connect", cmd)).ConfigureAwait(false);
    }

    public async Task<bool> SendDisconnectAsync()
    {
        if (_pipe is not { IsConnected: true }) return false;
        return await SendRequestAsync(new PipeRequest("disconnect")).ConfigureAwait(false);
    }

    public async Task<bool> SendResetNetworkAsync()
    {
        if (!await EnsureConnectedAsync(allowElevatedHelperPrompt: true).ConfigureAwait(false))
            return false;
        ApplyUserSystemProxy(false, null);
        return await SendRequestAsync(new PipeRequest("reset_network")).ConfigureAwait(false);
    }

    public async Task ShutdownAndDisconnectAsync()
    {
        ApplyUserSystemProxy(false, null);
        try
        {
            if (_pipe is not { IsConnected: true })
            {
                await TryConnectPipeAsync(PipeConstants.ServicePipeName, 300, CancellationToken.None).ConfigureAwait(false);
            }
            if (_pipe is { IsConnected: true })
            {
                var disconnectedTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                void OnConn(OpenVpnConnection c)
                {
                    if (!c.Active) disconnectedTcs.TrySetResult(true);
                }
                ConnectionUpdated += OnConn;
                try
                {
                    await SendRequestAsync(new PipeRequest(_usingHelper ? "shutdown" : "disconnect")).ConfigureAwait(false);
                    await Task.WhenAny(disconnectedTcs.Task, Task.Delay(2_500)).ConfigureAwait(false);
                }
                finally
                {
                    ConnectionUpdated -= OnConn;
                }
            }
        }
        catch { }
    }

    private async Task<bool> SendRequestAsync(PipeRequest req)
    {
        var w = _writer;
        if (w == null) return false;
        try
        {
            var json = PipeJson.Serialize(req);
            await w.WriteLineAsync(json).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex)
        {
            ConnectionLogStore.Append(Tag, $"IPC write error: {ex.Message}", isError: true);
            return false;
        }
    }

    private async Task ReadLoopAsync(NamedPipeClientStream pipe)
    {
        try
        {
            using var reader = new StreamReader(pipe, Encoding.UTF8, leaveOpen: true);
            while (!_disposeCts.IsCancellationRequested && pipe.IsConnected)
            {
                var line = await reader.ReadLineAsync(_disposeCts.Token).ConfigureAwait(false);
                if (line == null) break;
                if (string.IsNullOrWhiteSpace(line)) continue;

                var env = PipeJson.Deserialize<PipeEnvelope>(line);
                if (env == null) continue;

                switch (env.Kind)
                {
                    case "state" when env.Connection != null:
                        ConnectionUpdated?.Invoke(env.Connection);
                        break;
                    case "log" when !string.IsNullOrEmpty(env.LogMessage):
                        ConnectionLogStore.Append(env.LogTag ?? "Service", env.LogMessage, env.LogIsError);
                        break;
                    case "proxy_action":
                        ApplyUserSystemProxy(env.EnableSystemProxy == true, env.SystemProxyEndpoint);
                        break;
                    case "auth_report" when !string.IsNullOrEmpty(env.AccountId):
                        AccountAuthReported?.Invoke(env.AccountVerified == true, env.AccountId);
                        break;
                }
            }
        }
        catch { }
    }

    public void ApplyUserSystemProxy(bool enabled, string? hostPort)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(InternetSettingsPath, writable: true);
            if (key == null) return;
            key.SetValue("ProxyEnable", enabled ? 1 : 0, RegistryValueKind.DWord);
            if (enabled && !string.IsNullOrWhiteSpace(hostPort))
            {
                key.SetValue("ProxyServer", hostPort, RegistryValueKind.String);
                key.SetValue("ProxyOverride", "localhost;127.*;10.*;172.16.*;192.168.*;<local>", RegistryValueKind.String);
                File.WriteAllText(_proxyRecoveryPath, hostPort);
                ConnectionLogStore.Append(Tag, $"Applied Windows System Proxy {hostPort}");
            }
            else
            {
                try { if (File.Exists(_proxyRecoveryPath)) File.Delete(_proxyRecoveryPath); } catch { }
            }
            InternetSetOption(IntPtr.Zero, 39, IntPtr.Zero, 0);
            InternetSetOption(IntPtr.Zero, 37, IntPtr.Zero, 0);
        }
        catch (Exception ex)
        {
            ConnectionLogStore.Append(Tag, $"System proxy update warning: {ex.Message}");
        }
    }

    private void RecoverUserProxyIfDirty()
    {
        try
        {
            if (!File.Exists(_proxyRecoveryPath)) return;
            ApplyUserSystemProxy(false, null);
            ConnectionLogStore.Append(Tag, "Recovered Windows System Proxy after previous unclean exit");
        }
        catch { }
    }

    private void CleanupPipeOnly()
    {
        try { _writer?.Dispose(); } catch { }
        try { _pipe?.Dispose(); } catch { }
        _writer = null;
        _pipe = null;
    }

    public void Dispose()
    {
        _disposeCts.Cancel();
        CleanupPipeOnly();
        _connectGate.Dispose();
        _disposeCts.Dispose();
    }

    [DllImport("wininet.dll", SetLastError = true)]
    private static extern bool InternetSetOption(IntPtr hInternet, int dwOption, IntPtr lpBuffer, int dwBufferLength);
}
