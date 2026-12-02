using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using QobearVPN.Core.Ipc;
using QobearVPN.Core.Models;
using QobearVPN.Core.Storage;

namespace QobearVPN.Service;

public sealed class PipeServer : IDisposable
{
    private readonly string _pipeName;
    private readonly TunnelSessionManager _sessionMgr;
    private readonly CancellationTokenSource _cts = new();
    private readonly ConcurrentDictionary<int, StreamWriter> _clients = new();
    private int _clientSeq;

    public event Action? ShutdownRequested;

    public PipeServer(string pipeName, TunnelSessionManager sessionMgr)
    {
        _pipeName = pipeName;
        _sessionMgr = sessionMgr;

        _sessionMgr.StateChanged += OnStateChanged;
        _sessionMgr.SystemProxyActionRequested += OnSystemProxyAction;
        _sessionMgr.AccountAuthReported += OnAccountAuthReported;
        ConnectionLogStore.LogsChanged += OnLogsChanged;
    }

    public void Start()
    {
        _ = Task.Run(AcceptLoopAsync);
    }

    private async Task AcceptLoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            NamedPipeServerStream? pipe = null;
            try
            {
                var security = BuildPipeSecurity();
                pipe = NamedPipeServerStreamAcl.Create(
                    _pipeName,
                    PipeDirection.InOut,
                    NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous,
                    inBufferSize: 64 * 1024,
                    outBufferSize: 64 * 1024,
                    security);

                await pipe.WaitForConnectionAsync(_cts.Token).ConfigureAwait(false);
                var connectedPipe = pipe;
                pipe = null;
                _ = Task.Run(() => HandleClientAsync(connectedPipe));
            }
            catch (OperationCanceledException)
            {
                pipe?.Dispose();
                break;
            }
            catch
            {
                pipe?.Dispose();
                await Task.Delay(250, _cts.Token).ConfigureAwait(false);
            }
        }
    }

    private async Task HandleClientAsync(NamedPipeServerStream pipe)
    {
        int id = Interlocked.Increment(ref _clientSeq);
        using var ownedPipe = pipe;
        using var reader = new StreamReader(ownedPipe, Encoding.UTF8, leaveOpen: true);
        using var writer = new StreamWriter(ownedPipe, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };

        _clients[id] = writer;
        try
        {
            // Send immediate state snapshot
            await SendToClientAsync(writer, new PipeEnvelope("state", Connection: _sessionMgr.CurrentState)).ConfigureAwait(false);

            while (!_cts.IsCancellationRequested && ownedPipe.IsConnected)
            {
                var line = await reader.ReadLineAsync(_cts.Token).ConfigureAwait(false);
                if (line == null) break;
                if (string.IsNullOrWhiteSpace(line)) continue;

                var req = PipeJson.Deserialize<PipeRequest>(line);
                if (req == null) continue;

                switch (req.Type)
                {
                    case "ping":
                        await SendToClientAsync(writer, new PipeEnvelope("pong")).ConfigureAwait(false);
                        break;
                    case "get_state":
                        await SendToClientAsync(writer, new PipeEnvelope("state", Connection: _sessionMgr.CurrentState)).ConfigureAwait(false);
                        break;
                    case "connect":
                        if (req.Connect != null) _sessionMgr.EnqueueConnect(req.Connect);
                        break;
                    case "disconnect":
                        _sessionMgr.EnqueueDisconnect();
                        break;
                    case "reset_network":
                        _sessionMgr.ResetNetwork();
                        break;
                    case "shutdown":
                        _sessionMgr.EnqueueDisconnect();
                        ShutdownRequested?.Invoke();
                        break;
                }
            }
        }
        catch { }
        finally
        {
            _clients.TryRemove(id, out _);
        }
    }

    private void OnStateChanged(OpenVpnConnection conn) =>
        Broadcast(new PipeEnvelope("state", Connection: conn));

    private void OnSystemProxyAction(bool enable, string? endpoint) =>
        Broadcast(new PipeEnvelope("proxy_action", EnableSystemProxy: enable, SystemProxyEndpoint: endpoint));

    private void OnAccountAuthReported(bool accepted, string? accountId) =>
        Broadcast(new PipeEnvelope("auth_report", AccountVerified: accepted, AccountId: accountId));

    private void OnLogsChanged(IReadOnlyList<LogEntry> entries)
    {
        var last = entries.LastOrDefault();
        if (last != null)
        {
            Broadcast(new PipeEnvelope("log", LogTag: last.Tag, LogMessage: last.Message, LogIsError: last.IsError));
        }
    }

    private void Broadcast(PipeEnvelope env)
    {
        var line = PipeJson.Serialize(env);
        foreach (var kv in _clients)
        {
            try
            {
                lock (kv.Value)
                {
                    kv.Value.WriteLine(line);
                }
            }
            catch
            {
                _clients.TryRemove(kv.Key, out _);
            }
        }
    }

    private static Task SendToClientAsync(StreamWriter writer, PipeEnvelope env)
    {
        var line = PipeJson.Serialize(env);
        lock (writer)
        {
            writer.WriteLine(line);
        }
        return Task.CompletedTask;
    }

    private static PipeSecurity BuildPipeSecurity()
    {
        var ps = new PipeSecurity();
        ps.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            PipeAccessRights.FullControl,
            AccessControlType.Allow));
        ps.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            PipeAccessRights.FullControl,
            AccessControlType.Allow));
        ps.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null),
            PipeAccessRights.ReadWrite,
            AccessControlType.Allow));
        return ps;
    }

    public void Dispose()
    {
        _sessionMgr.StateChanged -= OnStateChanged;
        _sessionMgr.SystemProxyActionRequested -= OnSystemProxyAction;
        _sessionMgr.AccountAuthReported -= OnAccountAuthReported;
        ConnectionLogStore.LogsChanged -= OnLogsChanged;
        _cts.Cancel();
        _cts.Dispose();
    }
}
