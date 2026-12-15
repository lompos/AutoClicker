using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace AutoClicker;

/// <summary>
/// Zentrale App-Klasse: Einzelinstanz-Sperre (benannter Mutex), Hintergrund-Listener
/// zum Nach-Vorne-Holen bei Zweitstart, globale Fehlerbehandlung und Start des Hauptfensters.
/// </summary>
public partial class App : Application
{
    /// <summary>Name des benannten Mutex für die Einzelinstanz-Sperre (Verhalten Punkt 14).</summary>
    private const string MutexName = @"Local\AutoClicker.SingleInstance";

    /// <summary>Name des benannten Events, mit dem ein Zweitstart die laufende Instanz nach vorne holt.</summary>
    private const string ActivateEventName = @"Local\AutoClicker.Activate";

    /// <summary>Ordner für Einstellungen und Fehler-Log unter %APPDATA%\AutoClicker.</summary>
    private static readonly string LogDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AutoClicker");

    /// <summary>Voller Pfad des zentralen Fehler-Logs.</summary>
    private static string LogFilePath => Path.Combine(LogDirectory, "error.log");

    /// <summary>
    /// Hält den Mutex über die gesamte Prozesslaufzeit am Leben.
    /// Darf nicht disposed werden, sonst verliert die App die Sperre.
    /// </summary>
    private Mutex? _singleInstanceMutex;

    /// <summary>Benanntes Aktivierungs-Event; wird vom Zweitstart gesetzt und vom Listener-Thread bedient.</summary>
    private EventWaitHandle? _activateEvent;

    /// <summary>Referenz auf das Hauptfenster (wird bei einem Zweitstart nach vorne geholt).</summary>
    private MainWindow? _mainWindow;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // --- a) Einzelinstanz: nur eine App gleichzeitig ---
        _singleInstanceMutex = new Mutex(initiallyOwned: true, MutexName, out var createdNew);

        // Benanntes Event öffnen bzw. anlegen (beide Instanzen nutzen dasselbe Kernel-Objekt).
        _activateEvent = new EventWaitHandle(false, EventResetMode.ManualReset, ActivateEventName, out _);

        if (!createdNew)
        {
            // Es läuft bereits eine Instanz: deren Fenster über das Event nach vorne
            // holen und sich selbst sofort wieder beenden (kein eigenes Fenster).
            try
            {
                _activateEvent.Set();
            }
            catch
            {
                // Klappt das Nach-Vorne-Holen nicht (z. B. Race beim Start), beendet sich
                // diese Instanz still – die laufende Instanz bleibt unbeeindruckt.
            }

            Shutdown();
            return;
        }

        // Erste Instanz: im Hintergrund auf Aktivierungs-Signale weiterer Starts lauschen.
        StartActivateListener();

        // --- b) Globale Fehlerbehandlung: App bleibt geöffnet, alles mit Zeitstempel ins Log ---
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;

        // --- c) Hauptfenster zeigen ---
        _mainWindow = new MainWindow();
        _mainWindow.Show();
    }

    /// <summary>
    /// Hintergrund-Thread, der auf das Aktivierungs-Event wartet und bei jedem Signal
    /// das Hauptfenster über den Dispatcher nach vorne holt.
    /// </summary>
    private void StartActivateListener()
    {
        var listener = new Thread(() =>
        {
            try
            {
                var activateEvent = _activateEvent;
                if (activateEvent is null)
                {
                    return;
                }

                while (true)
                {
                    activateEvent.WaitOne();
                    // ManualReset-Event bleibt nach dem Setzen signalisiert – zurücksetzen,
                    // sonst würde die Schleife ohne Ende weiterlaufen (Drehschleife).
                    activateEvent.Reset();
                    Dispatcher.BeginInvoke(BringMainWindowToFront);
                }
            }
            catch
            {
                // Der Listener-Thread darf die App niemals zu Fall bringen.
            }
        })
        {
            IsBackground = true,
        };
        listener.Start();
    }

    /// <summary>
    /// Holt das Hauptfenster auf dem UI-Thread nach vorne (läuft über den Dispatcher).
    /// </summary>
    private void BringMainWindowToFront()
    {
        var window = _mainWindow;
        if (window is null)
        {
            return;
        }

        if (!window.IsVisible)
        {
            window.Show();
        }

        if (window.WindowState == WindowState.Minimized)
        {
            window.WindowState = WindowState.Normal;
        }

        window.Activate();

        // Topmost-Trick: holt das Fenster auch dann zuoberst, wenn der Focus woanders klemmt.
        window.Topmost = true;
        window.Topmost = false;
    }

    /// <summary>Nicht behandelte Fehler im UI-Thread: loggen, kurz melden, App weiterlaufen lassen.</summary>
    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        LogError(e.Exception, "UI-Thread");

        MessageBox.Show(
            $"Es ist ein Fehler aufgetreten:\n\n{e.Exception.Message}\n\n" +
            $"Details: {LogFilePath}\nDas Programm bleibt geöffnet.",
            "AutoClicker – Fehler",
            MessageBoxButton.OK,
            MessageBoxImage.Warning);

        e.Handled = true;
    }

    /// <summary>Nicht behandelte Fehler in Hintergrund-Threads: nur ins Log.</summary>
    private void OnDomainUnhandledException(object? sender, UnhandledExceptionEventArgs e)
    {
        LogError(e.ExceptionObject as Exception ?? new Exception($"Unbekannter Fehler: {e.ExceptionObject}"), "Hintergrund");
    }

    /// <summary>Vergessene Task-Fehler: ins Log und als beobachtet markieren (verhindert einen Crash beim GC).</summary>
    private void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        LogError(e.Exception, "Task");
        e.SetObserved();
    }

    /// <summary>
    /// Gemeinsame Fehler-Protokollierung: hängt die Ausnahme mit Zeitstempel an
    /// %APPDATA%\AutoClicker\error.log an. Wirft niemals selbst.
    /// </summary>
    private static void LogError(Exception exception, string context)
    {
        try
        {
            Directory.CreateDirectory(LogDirectory);
            var entry = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] ({context}) {exception}{Environment.NewLine}{Environment.NewLine}";
            File.AppendAllText(LogFilePath, entry);
        }
        catch
        {
            // Loggen darf unter keinen Umständen werfen – sonst droht ein Absturz im Absturz.
        }
    }
}
