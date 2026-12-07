using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using System.Windows;

namespace RoNModSwitcher.App;

public partial class App : Application
{
    public const string SingleInstanceMutexName = @"Local\VosienStudio.RoNModSwitcher.SingleInstance";
    public const string BringToFrontEventName = @"Local\VosienStudio.RoNModSwitcher.BringToFront";
    public const string IpcPipeName = "VosienStudio.RoNModSwitcher.IpcPipe";

    private Mutex? _instanceMutex;
    private EventWaitHandle? _bringToFrontEvent;

    protected override void OnStartup(StartupEventArgs e)
    {
        var nxmArg = e.Args.FirstOrDefault(a =>
            !string.IsNullOrWhiteSpace(a) &&
            a.Trim().Trim('"').StartsWith("nxm://", StringComparison.OrdinalIgnoreCase))?.Trim().Trim('"');

        _instanceMutex = new Mutex(initiallyOwned: true, SingleInstanceMutexName, out bool createdNew);
        if (!createdNew)
        {
            if (HasVisibleExistingWindow())
            {
                if (!string.IsNullOrWhiteSpace(nxmArg))
                {
                    TrySendNxmToExistingInstance(nxmArg);
                }
                TrySignalExistingInstance();
                _instanceMutex.Dispose();
                _instanceMutex = null;
                Shutdown(0);
                return;
            }
            // Existing process has no visible window (e.g. non-interactive or lingering); continue launching with WebView2 fallback
            _instanceMutex.Dispose();
            _instanceMutex = null;
        }

        _bringToFrontEvent = new EventWaitHandle(false, EventResetMode.AutoReset, BringToFrontEventName);

        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            LogFatal("AppDomain.UnhandledException", args.ExceptionObject as Exception);

        DispatcherUnhandledException += (_, args) =>
        {
            LogFatal("DispatcherUnhandledException", args.Exception);
            args.Handled = true;
            MessageBox.Show(
                $"Unexpected error:\n{args.Exception.Message}\n\nLog: {GetLogPath()}",
                "Vosien Mod Manager — Error",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(1);
        };

        TaskScheduler.UnobservedTaskException += (_, args) =>
            LogFatal("UnobservedTaskException", args.Exception);

        base.OnStartup(e);

        try
        {
            var window = new MainWindow(_bringToFrontEvent, nxmArg);
            window.Show();
        }
        catch (Exception ex)
        {
            LogFatal("MainWindow.OnStartup", ex);
            MessageBox.Show(
                $"Startup error:\n{ex.Message}",
                "Vosien Mod Manager — Startup Error",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try { _bringToFrontEvent?.Dispose(); } catch { }
        try
        {
            if (_instanceMutex is not null)
            {
                _instanceMutex.ReleaseMutex();
                _instanceMutex.Dispose();
            }
        }
        catch { }

        base.OnExit(e);
    }

    private static bool HasVisibleExistingWindow()
    {
        try
        {
            var currentPid = Environment.ProcessId;
            var currentName = Process.GetCurrentProcess().ProcessName;
            var names = new[] { currentName, "RoNModSwitcher", "VosienModManager" }
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .Distinct(StringComparer.OrdinalIgnoreCase);

            foreach (var name in names)
            {
                foreach (var proc in Process.GetProcessesByName(name))
                {
                    try
                    {
                        if (proc.Id != currentPid &&
                            (proc.MainWindowHandle != IntPtr.Zero || (DateTime.Now - proc.StartTime).TotalSeconds < 5))
                        {
                            return true;
                        }
                    }
                    finally
                    {
                        proc.Dispose();
                    }
                }
            }
        }
        catch { }
        return false;
    }

    private static void TrySignalExistingInstance()
    {
        try
        {
            using var ev = EventWaitHandle.OpenExisting(BringToFrontEventName);
            ev.Set();
        }
        catch
        {
            // Existing instance might still be starting up
        }
    }

    private static void TrySendNxmToExistingInstance(string nxmUri)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", IpcPipeName, PipeDirection.Out);
            client.Connect(1200);
            using var writer = new StreamWriter(client, Encoding.UTF8, leaveOpen: false);
            writer.WriteLine(nxmUri);
            writer.Flush();
        }
        catch
        {
            // Existing instance pipe might not be ready yet
        }
    }

    private static string GetLogPath()
    {
        var dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "VosienStudio",
            "RoNModSwitcher");
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, "error.log");
    }

    private static void LogFatal(string source, Exception? ex)
    {
        try
        {
            File.AppendAllText(
                GetLogPath(),
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] [{source}]\r\n{ex}\r\n\r\n");
        }
        catch { }
    }
}
