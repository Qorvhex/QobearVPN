using System.IO.Pipes;
using System.Text;
using System.Windows;
using QobearVPN.App.Themes;
using QobearVPN.App.ViewModels;
using QobearVPN.Core.Storage;

namespace QobearVPN.App;

public partial class App : System.Windows.Application
{
    private const string SingleInstanceMutexName = @"Local\QobearVPN_Desktop_SingleInstance_v2";
    private const string ActivatePipeName = "QobearVPN.UI.Activate.v2";

    private Mutex? _instanceMutex;
    private CancellationTokenSource? _activateCts;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _instanceMutex = new Mutex(initiallyOwned: true, SingleInstanceMutexName, out bool createdNew);
        if (!createdNew)
        {
            SignalExistingInstance();
            Shutdown(0);
            return;
        }

        bool startMinimized = e.Args.Any(a => string.Equals(a, "--minimized", StringComparison.OrdinalIgnoreCase));
        var vm = new MainViewModel();
        ThemeManager.ApplyTheme(vm.Settings.ThemeMode);

        var mainWin = new MainWindow(vm, startMinimized);
        MainWindow = mainWin;
        StartActivationListener(mainWin);

        if (!startMinimized)
        {
            mainWin.Show();
        }
    }

    private void StartActivationListener(MainWindow mainWin)
    {
        _activateCts = new CancellationTokenSource();
        var tok = _activateCts.Token;
        _ = Task.Run(async () =>
        {
            while (!tok.IsCancellationRequested)
            {
                try
                {
                    using var server = new NamedPipeServerStream(
                        ActivatePipeName,
                        PipeDirection.In,
                        1,
                        PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous);
                    await server.WaitForConnectionAsync(tok).ConfigureAwait(false);
                    await Dispatcher.InvokeAsync(mainWin.RestoreFromTray);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch
                {
                    await Task.Delay(250, tok).ConfigureAwait(false);
                }
            }
        }, tok);
    }

    private static void SignalExistingInstance()
    {
        try
        {
            using var client = new NamedPipeClientStream(".", ActivatePipeName, PipeDirection.Out);
            client.Connect(600);
            client.Write(Encoding.UTF8.GetBytes("SHOW\n"));
        }
        catch { }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _activateCts?.Cancel();
        _activateCts?.Dispose();
        _instanceMutex?.ReleaseMutex();
        _instanceMutex?.Dispose();
        base.OnExit(e);
    }
}
