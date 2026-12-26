using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using OpenClock.Services;

namespace OpenClock;

public partial class App : Application
{
    private const string SingleInstanceMutexName = @"Local\OpenClock.SingleInstance.Mutex";
    private Mutex? _singleInstanceMutex;
    private bool _ownsMutex;
    private Window? _window;

    public static AppServices Services { get; private set; } = null!;
    public static MainWindow? MainWindowInstance { get; private set; }

    public App()
    {
        InitializeComponent();
        UnhandledException += OnAppUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        _singleInstanceMutex = new Mutex(initiallyOwned: true, SingleInstanceMutexName, out _ownsMutex);
        if (!_ownsMutex)
        {
            // Another instance is already running; exit cleanly so state.json is never contended.
            Exit();
            return;
        }

        var dispatcher = DispatcherQueue.GetForCurrentThread();
        Services = new AppServices(dispatcher);
        Services.Log.Info("OpenClock starting up.");

        var mainWindow = new MainWindow();
        _window = mainWindow;
        MainWindowInstance = mainWindow;
        mainWindow.Closed += OnMainWindowClosed;
        mainWindow.Activate();
    }

    private void OnMainWindowClosed(object sender, WindowEventArgs args)
    {
        try
        {
            Services?.Log.Info("OpenClock shutting down.");
            Services?.Dispose();
        }
        catch
        {
            // Suppress shutdown exceptions.
        }
        finally
        {
            if (_ownsMutex && _singleInstanceMutex is not null)
            {
                try
                {
                    _singleInstanceMutex.ReleaseMutex();
                }
                catch
                {
                }

                _singleInstanceMutex.Dispose();
                _singleInstanceMutex = null;
                _ownsMutex = false;
            }
        }
    }

    private void OnAppUnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs e)
    {
        WriteEmergencyLog("WinUI UnhandledException", e.Exception);
        e.Handled = true;
    }

    private void OnDomainUnhandledException(object sender, System.UnhandledExceptionEventArgs e)
    {
        WriteEmergencyLog("AppDomain UnhandledException", e.ExceptionObject as Exception);
    }

    private void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        WriteEmergencyLog("UnobservedTaskException", e.Exception);
        e.SetObserved();
    }

    private static void WriteEmergencyLog(string source, Exception? ex)
    {
        try
        {
            if (Services?.Log is not null)
            {
                Services.Log.Error(source, ex);
                return;
            }

            var log = new LogService();
            log.Error(source, ex);
        }
        catch
        {
        }
    }
}
