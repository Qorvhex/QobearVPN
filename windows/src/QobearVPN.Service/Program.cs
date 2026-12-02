using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using QobearVPN.Core.Ipc;
using QobearVPN.Core.Storage;

namespace QobearVPN.Service;

internal static class Program
{
    public static async Task Main(string[] args)
    {
        bool isElevatedHelper = args.Contains("--elevated-helper", StringComparer.OrdinalIgnoreCase);
        if (isElevatedHelper)
        {
            await RunElevatedHelperAsync(args).ConfigureAwait(false);
            return;
        }

        var builder = Host.CreateApplicationBuilder(args);
        builder.Services.AddWindowsService(options =>
        {
            options.ServiceName = PipeConstants.ServiceName;
        });
        builder.Services.AddHostedService<QobearWindowsServiceHost>();
        using var host = builder.Build();
        await host.RunAsync().ConfigureAwait(false);
    }

    private static async Task RunElevatedHelperAsync(string[] args)
    {
        string pipeName = GetArgValue(args, "--pipe") ?? PipeConstants.ServicePipeName;
        int parentPid = int.TryParse(GetArgValue(args, "--parent-pid"), out int pid) ? pid : 0;

        var net = new WindowsNetworkManager();
        using var sessionMgr = new TunnelSessionManager(net, runningAsService: false);
        using var server = new PipeServer(pipeName, sessionMgr);
        var exitSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        server.ShutdownRequested += () => exitSignal.TrySetResult();
        server.Start();

        if (parentPid > 0)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    using var proc = Process.GetProcessById(parentPid);
                    await proc.WaitForExitAsync().ConfigureAwait(false);
                }
                catch { }
                ConnectionLogStore.Append("Helper", "Parent UI process exited; cleaning up tunnel");
                sessionMgr.EnqueueDisconnect();
                await Task.Delay(1_200).ConfigureAwait(false);
                exitSignal.TrySetResult();
            });
        }

        await exitSignal.Task.ConfigureAwait(false);
    }

    private static string? GetArgValue(string[] args, string key)
    {
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], key, StringComparison.OrdinalIgnoreCase))
                return args[i + 1];
        }
        return null;
    }
}

internal sealed class QobearWindowsServiceHost : BackgroundService
{
    private WindowsNetworkManager? _net;
    private TunnelSessionManager? _sessionMgr;
    private PipeServer? _pipeServer;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _net = new WindowsNetworkManager();
        _sessionMgr = new TunnelSessionManager(_net, runningAsService: true);
        _pipeServer = new PipeServer(PipeConstants.ServicePipeName, _sessionMgr);
        _pipeServer.Start();

        try
        {
            await Task.Delay(Timeout.Infinite, stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
    }

    public override Task StopAsync(CancellationToken cancellationToken)
    {
        _pipeServer?.Dispose();
        _sessionMgr?.Dispose();
        return base.StopAsync(cancellationToken);
    }
}
