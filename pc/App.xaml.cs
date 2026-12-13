using System.Net.Sockets;
using System.Windows;

namespace HangHid;

public partial class App : Application
{
    private const string MutexName = "HangHid.SingleInstance";
    private const string ShowEventName = "HangHid.Show";

    private Mutex? singleInstance;
    private EventWaitHandle? showEvent;
    private AudioEngine? engine;
    private MainWindow? window;
    private TrayIcon? tray;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Csak egy példány fusson: a második csak előhozza az elsőt.
        singleInstance = new Mutex(true, MutexName, out bool isFirst);
        if (!isFirst)
        {
            try { EventWaitHandle.OpenExisting(ShowEventName).Set(); } catch { /* nem baj */ }
            Shutdown();
            return;
        }

        showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        var listener = new Thread(() =>
        {
            while (showEvent.WaitOne())
                Dispatcher.InvokeAsync(ShowMainWindow);
        })
        { IsBackground = true, Name = "HangHid.ShowListener" };
        listener.Start();

        DispatcherUnhandledException += (_, args) =>
        {
            Log.Write($"Váratlan hiba: {args.Exception}");
            args.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            Log.Write($"Végzetes hiba: {args.ExceptionObject}");
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Log.Write($"Háttérfeladat hiba: {args.Exception}");
            args.SetObserved();
        };

        var settings = AppSettings.Load();
        engine = new AudioEngine(settings);
        try
        {
            engine.Start();
        }
        catch (SocketException ex) when (ex.SocketErrorCode == SocketError.AddressAlreadyInUse)
        {
            MessageBox.Show($"A {Protocol.Port}-es UDP port foglalt. Fut már a HangHíd vagy egy régebbi verziója?",
                "HangHíd", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown();
            return;
        }

        window = new MainWindow(engine);
        tray = new TrayIcon(engine, ShowMainWindow, ExitApplication);
        window.StatusTextChanged += text => tray.SetToolTip(text);

        bool startHidden = e.Args.Any(a => a.Equals("--minimized", StringComparison.OrdinalIgnoreCase));
        if (!startHidden)
            window.Show();
    }

    private void ShowMainWindow()
    {
        if (window == null) return;
        window.Show();
        if (window.WindowState == WindowState.Minimized)
            window.WindowState = WindowState.Normal;
        window.Activate();
    }

    private void ExitApplication()
    {
        window?.CloseForReal();
        tray?.Dispose();
        engine?.Dispose();
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        tray?.Dispose();
        singleInstance?.Dispose();
        base.OnExit(e);
    }
}
