using AutoClicker.Input;
using AutoClicker.Native;

namespace AutoClicker.Core;

/// <summary>
/// Gesamtzustand des AutoClickers für die Oberfläche: AUS, scharf (wartet auf den
/// Auslöser) oder klickt gerade.
/// </summary>
public enum ClickerState
{
    /// <summary>AUS – Auslöser werden nicht ausgewertet (Not-Aus funktioniert immer).</summary>
    Off,

    /// <summary>AN – wartet auf den Auslöser.</summary>
    Armed,

    /// <summary>AN – klickt gerade.</summary>
    Clicking,
}

/// <summary>
/// Verbindet <see cref="InputHook"/> und <see cref="ClickEngine"/>: wertet den Auslöser des
/// aktiven Profils aus (Halten/Umschalten), überwacht die Not-Aus-Taste und erledigt die
/// Tasten- und Positions-Erfassung für die Oberfläche.
/// Der Handler läuft auf dem Hook-Thread und darf dort NIEMALS blockieren (Spezifikation,
/// Punkt 8): keine Wartezeit, kein Dispatcher.Invoke, kein Datei-Zugriff. UI-Benachrichtigungen
/// gehen ausschließlich per <see cref="SynchronizationContext.Post"/> an den im Konstruktor
/// gemerkten Kontext. Alle geschluckten Down-Ereignisse werden über <c>swallowUps</c> erinnert,
/// damit kein zugehöriges Up an andere Programme durchrutscht (es wäre ein „Klick aus dem
/// Nichts“) und keine Taste hängen bleibt.
/// </summary>
public sealed class ClickerController : IDisposable
{
    /// <summary>Mausrad-Auslöser hat kein „Halten“ → erzwingt Umschalten (Spezifikation, Punkt 2).</summary>
    private const ClickerMode WheelTriggerMode = ClickerMode.Toggle;

    /// <summary>Entprellzeit für Mausrad-Auslöser: schnelle Rollen → nur eine Umschaltung.</summary>
    private const long WheelTriggerDebounceMs = 350;

    /// <summary>Esc bricht jede laufende Erfassung ab (Ergebnis null).</summary>
    private static readonly InputKey EscapeKey = InputKey.Keyboard(NativeMethods.VK_ESCAPE);

    private readonly InputHook _hook = new();
    private readonly ClickEngine _engine = new();

    /// <summary>UI-Kontext aus dem Konstruktoraufruf; null, wenn keiner existiert (dann inline).</summary>
    private readonly SynchronizationContext? _uiContext;

    // ---------------------------------------------------------------------------
    // Hook-Thread-Zustand (wird ausschließlich im Hook-Callback gelesen/geschrieben:
    // beide Hook-Callbacks laufen auf demselben Hook-Thread → keine Sperre nötig)
    // ---------------------------------------------------------------------------

    /// <summary>
    /// Tasten, deren nächstes Up (und deren Repeats) geschluckt werden muss, weil ihr Down
    /// bereits geschluckt wurde. Up → schlucken und entfernen; Repeat → schlucken.
    /// </summary>
    private readonly HashSet<InputKey> _swallowUps = new();

    /// <summary>Zeitpunkt (Tick 64) des letzten akzeptierten Mausrad-Auslösers, 0 = keiner.</summary>
    private long _lastWheelTriggerTicks;

    // ---------------------------------------------------------------------------
    // Zustände, die vom UI-Thread gesetzt und vom Hook-Thread gelesen werden (volatile)
    // ---------------------------------------------------------------------------

    /// <summary>Aktueller Profil-Schnappschuss (Klon), null = nichts auslösen.</summary>
    private volatile ClickerProfile? _profile;

    /// <summary>AN/AUS-Schalter.</summary>
    private volatile bool _armed;

    /// <summary>Not-Aus-Taste (Standard F8), gilt auch bei Armed = false.</summary>
    private volatile InputKey _emergencyStopKey = InputKey.DefaultEmergencyStop;

    // Laufende Erfassung (CaptureKeyAsync/CapturePositionAsync): wird vom UI-Thread per
    // Interlocked.Exchange gesetzt, vom Hook-Thread per Volatile.Read gelesen und über
    // Interlocked.CompareExchange abgebaut. Volatile-Feld + Interlocked statt Sperre:
    // der Hook-Callback braucht so niemals zu warten. Zugriff NUR über Volatile/Interlocked.
    private CaptureSession? _capture;

    private bool _disposed;

    /// <summary>Benachrichtigt die Oberfläche über Zustands-/Zähleränderungen, immer im UI-Kontext.</summary>
    public event Action? StateChanged;

    /// <summary>Feuert nach einem Not-Aus (auch durch die Taste), immer im UI-Kontext.</summary>
    public event Action? EmergencyStopTriggered;

    /// <summary>
    /// Im UI-Thread erzeugen: merkt sich <see cref="SynchronizationContext.Current"/> als
    /// Ziel für alle Ereignisse.
    /// </summary>
    public ClickerController()
    {
        _uiContext = SynchronizationContext.Current;

        // Engine meldet Start/Stopp von ihrem Thread → Zustandswechsel in den UI-Kontext stellen.
        _engine.Started += OnEngineStarted;
        _engine.Stopped += OnEngineStopped;

        // Sicherheit (Spezifikation, Punkt 6): bei Programmende oder ungefangener Exception
        // garantiert alles Loslassen, was die Engine gedrückt hält.
        AppDomain.CurrentDomain.ProcessExit += OnProcessExit;
        AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;
    }

    // ---------------------------------------------------------------------------
    // Lebenszyklus
    // ---------------------------------------------------------------------------

    /// <summary>
    /// Startet den Hook (Hook-Thread mit eigener Nachrichtenschleife). Mehrfacher Aufruf ist
    /// unkritisch. Schlägt der Start fehl, wirft <see cref="InputHook.Start"/> – der
    /// AN/AUS-Schalter (<see cref="Armed"/>) bleibt dabei unverändert.
    /// </summary>
    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        // OwnWindowHandle wird über den Setter live an Engine.OwnWindowHandle durchgereicht.
        _hook.Handler = HandleInput;
        _hook.Start();
    }

    /// <summary>
    /// Fährt alles herunter: scharf AUS, Klicken stoppen, loslassen, Hooks und Engine
    /// entsorgen, offene Erfassungen mit null beenden, alle Ereignisse abmelden.
    /// Mehrfacher Aufruf ist erlaubt.
    /// </summary>
    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        // 1) Klicken sofort stoppen und gehaltene Tasten loslassen (bevor irgendetwas entsorgt wird).
        _armed = false;
        _engine.Stop();
        _engine.ReleaseAll();

        // 2) Domain- und Engine-Ereignisse abmelden.
        AppDomain.CurrentDomain.ProcessExit -= OnProcessExit;
        AppDomain.CurrentDomain.UnhandledException -= OnUnhandledException;
        _engine.Started -= OnEngineStarted;
        _engine.Stopped -= OnEngineStopped;

        // 3) Hook zuerst loswerden → keine Hook-Callback-Restarbeiten mehr gegen eine
        //    bereits entsorgte Engine.
        _hook.Handler = null;
        _hook.Dispose();

        _engine.Dispose();

        // 4) Offene Erfassungen mit null beenden, damit kein UI-Wartender hängt.
        Interlocked.Exchange(ref _capture, null)?.CompleteWithNull();

        // 5) UI-Handler abmelden.
        StateChanged = null;
        EmergencyStopTriggered = null;
    }

    // ---------------------------------------------------------------------------
    // Öffentliche Zustände
    // ---------------------------------------------------------------------------

    /// <summary>Handle des eigenen Fensters (durchgereicht an <see cref="ClickEngine.OwnWindowHandle"/>).</summary>
    public IntPtr OwnWindowHandle
    {
        get => _engine.OwnWindowHandle;
        set => _engine.OwnWindowHandle = value;
    }

    /// <summary>
    /// AN/AUS-Schalter. false stoppt ein laufendes Klicken sofort und lässt alles los.
    /// true allein löst noch nichts aus – erst der Auslöser-Taste des Profils startet die Engine.
    /// </summary>
    public bool Armed
    {
        get => _armed;
        set
        {
            bool previous = _armed;
            _armed = value;

            if (!value)
            {
                _engine.Stop();
                _engine.ReleaseAll();
            }

            if (previous != value)
                PostStateChanged();
        }
    }

    /// <summary>Aktueller Zustand für die Statusanzeige: AUS / wartet / klickt.</summary>
    public ClickerState State => !_armed
        ? ClickerState.Off
        : _engine.IsRunning ? ClickerState.Clicking : ClickerState.Armed;

    /// <summary>Anzahl ausgeführter Klicks der Engine (UI holt sich den Wert selbst ab).</summary>
    public long ClickCount => _engine.ClickCount;

    /// <summary>Not-Aus-Taste (Standard F8). Gilt auch im Zustand AUS und wird immer geschluckt.</summary>
    public InputKey EmergencyStopKey
    {
        get => _emergencyStopKey;
        set => _emergencyStopKey = value ?? throw new ArgumentNullException(nameof(value));
    }

    /// <summary>
    /// Speichert <paramref name="profile"/> als neuen Schnappschuss (Klon), den der Hook-Thread
    /// liest. Änderungen am übergebenen Objekt wirken sich nicht mehr auf die Steuerung aus.
    /// </summary>
    public void UpdateProfile(ClickerProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        _profile = profile.Clone();
    }

    // ---------------------------------------------------------------------------
    // Not-Aus
    // ---------------------------------------------------------------------------

    /// <summary>
    /// Stoppt sofort jedes Klicken, lässt alle gehaltenen Tasten los und stellt AN/AUS auf AUS.
    /// Auch von außen aufrufbar und mehrmals hintereinander harmlos aufrufbar;
    /// <see cref="EmergencyStopTriggered"/> und <see cref="StateChanged"/> laufen im UI-Kontext.
    /// </summary>
    public void EmergencyStop()
    {
        _engine.Stop();
        _engine.ReleaseAll();
        _armed = false;

        PostEmergencyStopTriggered();
        PostStateChanged();
    }

    // ---------------------------------------------------------------------------
    // Tasten- und Positions-Erfassung („Klicken und Taste drücken“, Spezifikation Punkte 10/13)
    // ---------------------------------------------------------------------------

    /// <summary>
    /// Erfasst die als Nächstes gedrückte Taste (Tastatur, Maustaste oder Mausrad; Ereignis
    /// wird geschluckt). Esc bricht ab → Ergebnis null. Eine neue Erfassung ersetzt eine alte
    /// (die alte endet mit null).
    /// </summary>
    public Task<InputKey?> CaptureKeyAsync() => BeginCapture(forPosition: false).Key!.Task;

    /// <summary>
    /// Erfasst die Bildschirmkoordinaten des nächsten Linksklicks (Klick wird geschluckt).
    /// Esc bricht ab → Ergebnis null. Eine neue Erfassung ersetzt eine alte.
    /// </summary>
    public Task<(int X, int Y)?> CapturePositionAsync() => BeginCapture(forPosition: true).Position!.Task;

    /// <summary>Bricht eine laufende Erfassung ab (Ergebnis null). Ohne laufende Erfassung ohne Wirkung.</summary>
    public void CancelCapture()
    {
        Interlocked.Exchange(ref _capture, null)?.CompleteWithNull();
    }

    private CaptureSession BeginCapture(bool forPosition)
    {
        var session = new CaptureSession(forPosition);

        // Nach Dispose kann niemand mehr liefern → sofort mit null abschließen.
        if (_disposed)
        {
            session.CompleteWithNull();
            return session;
        }

        // Nur eine aktive Erfassung: die alte wird mit null beendet.
        Interlocked.Exchange(ref _capture, session)?.CompleteWithNull();
        return session;
    }

    /// <summary>
    /// Eine laufende Erfassung. Erzeugt/abgebaut vom UI-Thread, abgeschlossen vom Hook-Thread;
    /// die TaskCompletionSources laufen mit RunContinuationsAsynchronously, damit die
    /// UI-Fortsetzung niemals synchron im Hook-Callback läuft.
    /// </summary>
    private sealed class CaptureSession
    {
        public CaptureSession(bool forPosition)
        {
            ForPosition = forPosition;
            if (forPosition)
                Position = new TaskCompletionSource<(int X, int Y)?>(TaskCreationOptions.RunContinuationsAsynchronously);
            else
                Key = new TaskCompletionSource<InputKey?>(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        /// <summary>true = Positions-Erfassung (Linksklick), false = Tasten-Erfassung.</summary>
        public bool ForPosition { get; }

        /// <summary>Nur bei Tasten-Erfassung gesetzt.</summary>
        public TaskCompletionSource<InputKey?>? Key { get; }

        /// <summary>Nur bei Positions-Erfassung gesetzt.</summary>
        public TaskCompletionSource<(int X, int Y)?>? Position { get; }

        /// <summary>Schließt, was vorhanden ist, mit null ab (Abbruch, Ersetzen, Dispose).</summary>
        public void CompleteWithNull()
        {
            Key?.TrySetResult(null);
            Position?.TrySetResult(null);
        }
    }

    // ---------------------------------------------------------------------------
    // Hook-Callback-Logik (Hook-Thread, muss in Mikrosekunden fertig sein)
    // ---------------------------------------------------------------------------

    /// <summary>
    /// Prüft jedes vom Hook gemeldete Ereignis in fester Reihenfolge:
    /// 1) Up/Repeat aus <c>swallowUps</c> → schlucken;
    /// 2) laufende Erfassung → bedienen (sonstige Logik pausiert);
    /// 3) Not-Aus-Taste → Not-Aus, immer geschluckt;
    /// 4) nicht scharf → alles durchlassen;
    /// 5) Auslöser des Profils → Engine starten/stoppen, ggf. schlucken;
    /// 6) alles andere durchlassen.
    /// Rückgabe true = Ereignis schlucken (Hook liefert es an kein anderes Programm mehr).
    /// </summary>
    private bool HandleInput(InputEvent ev)
    {
        // (1) Zu einem zuvor geschluckten Down gehörige Ereignisse: Up schlucken und
        //     aus der Menge entfernen, Repeats weiter schlucken. Wichtig: Das Loslassen
        //     des Auslösers MUSS auch das hier geschluckte Up im Halten-Modus die Engine
        //     stoppen lassen – sonst liefen die Klicks nach dem Loslassen weiter.
        if (!ev.IsDown)
        {
            if (_swallowUps.Remove(ev.Key))
            {
                StopHoldModeIfTriggerUp(ev.Key);
                return true;
            }
        }
        else if (ev.IsRepeat && _swallowUps.Contains(ev.Key))
        {
            return true;
        }

        // (2) Laufende Erfassung: hat Vorrang, keine andere Logik (kein Not-Aus, kein Auslöser).
        var session = Volatile.Read(ref _capture);
        if (session is not null)
            return HandleCaptureEvent(session, ev);

        // (3) Not-Aus: funktioniert immer (auch bei Armed = false) und wird immer geschluckt.
        if (ev.IsDown && ev.Key == _emergencyStopKey)
        {
            EmergencyStop();
            _swallowUps.Add(ev.Key);
            return true;
        }

        // (4) Nicht scharf → alles normal an die Programme durchlassen.
        if (!_armed)
            return false;

        // (5) Auslöser des aktiven Profils.
        var profile = _profile;
        if (profile is null || ev.Key != profile.Trigger)
            return false;

        return HandleTriggerEvent(profile, ev);
    }

    /// <summary>Behandelt ein Ereignis, während eine Erfassung aktiv ist (Regel 2).</summary>
    private bool HandleCaptureEvent(CaptureSession session, InputEvent ev)
    {
        // Nur echte neue Down-Ereignisse zählen; Ups und Tastatur-Repeats normal durchlassen.
        if (!ev.IsDown || ev.IsRepeat)
            return false;

        bool cancelled = ev.Key == EscapeKey;

        // Positions-Erfassung: nur Linksklick übernimmt Koordinaten, sonst nur Esc als Abbruch.
        if (session.ForPosition && !cancelled && ev.Key != InputKey.MouseLeft)
            return false;

        // Session genau einmal abbauen (gewinnt gegen CancelCapture/erneue Erfassung).
        if (Interlocked.CompareExchange(ref _capture, null, session) != session)
            return false; // wurde schon ersetzt/abgebrochen → Ereignis durchreichen

        if (session.ForPosition)
            session.Position!.TrySetResult(cancelled ? null : (ev.X, ev.Y));
        else
            session.Key!.TrySetResult(cancelled ? null : ev.Key);

        // Down schlucken – auch bei Esc, sonst würde das zugehörige Up durchrutschen.
        _swallowUps.Add(ev.Key);
        return true;
    }

    /// <summary>Behandelt Ereignisse der Auslöser-Taste des Profils (Regel 5).</summary>
    private bool HandleTriggerEvent(ClickerProfile profile, InputEvent ev)
    {
        bool wheelTrigger = profile.Trigger.IsWheel;
        ClickerMode mode = wheelTrigger ? WheelTriggerMode : profile.Mode;

        // Auslöser-Ereignisse schlucken, wenn BlockTrigger an ist oder Auslöser == Ziel
        // (Spezifikation, Punkt 3 – sonst erzeugt jeder echte Druck auch noch einen Ziel-Klick).
        bool swallow = profile.BlockTrigger || profile.Trigger == profile.Target;

        if (ev.IsDown)
        {
            if (ev.IsRepeat)
                return swallow; // Repeat ändert nichts, wird nur ggf. geschluckt

            if (wheelTrigger)
            {
                // Entprellen: beim schnellen Rollen zählt nur die erste Raste.
                long now = Environment.TickCount64;
                if (now - _lastWheelTriggerTicks < WheelTriggerDebounceMs)
                    return swallow;
                _lastWheelTriggerTicks = now;
            }

            if (mode == ClickerMode.Hold)
            {
                _engine.Start(profile);
            }
            else // Toggle
            {
                if (_engine.IsRunning)
                    _engine.Stop();
                else
                    _engine.Start(profile);
            }

            if (swallow)
                _swallowUps.Add(ev.Key); // geschlucktes Down → Up/Repeats über Regel 1 beseitigen
            return swallow;
        }

        // Up: bei Halten Loslassen = Stopp. Bei Umschalten und bei Mausrad hat Up keine Bedeutung
        // (Mausrad sendet ohnehin kein Up).
        if (mode == ClickerMode.Hold)
            _engine.Stop();
        return swallow;
    }

    /// <summary>
    /// Loslassen des Auslösers im Halten-Modus stoppt die Engine. Wird von Regel 1 gebraucht,
    /// weil das Up eines geschluckten Auslösers nie bis zur Auslöser-Behandlung (Regel 5)
    /// durchkommt. Ein Stopp im Nichts ist unkritisch (<see cref="ClickEngine.Stop"/> signalisiert nur).
    /// </summary>
    private void StopHoldModeIfTriggerUp(InputKey key)
    {
        var profile = _profile;
        if (profile is null || key != profile.Trigger)
            return;

        ClickerMode mode = profile.Trigger.IsWheel ? WheelTriggerMode : profile.Mode;
        if (mode == ClickerMode.Hold)
            _engine.Stop();
    }

    // ---------------------------------------------------------------------------
    // Engine-/Domain-Ereignisse und Posten in den UI-Kontext
    // ---------------------------------------------------------------------------

    private void OnEngineStarted() => PostStateChanged();

    private void OnEngineStopped(EngineStopReason reason) => PostStateChanged();

    private void OnProcessExit(object? sender, EventArgs e) => _engine.ReleaseAll();

    private void OnUnhandledException(object? sender, UnhandledExceptionEventArgs e) => _engine.ReleaseAll();

    /// <summary>
    /// Reicht eine Aktion an den UI-Kontext weiter (postet, ohne zu warten). Ohne gemerkten Kontext
    /// (z. B. ohne UI) läuft die Aktion sofort auf dem aktuellen Thread; ein nicht mehr
    /// annahmefähiger Kontext (Dispatcher beim Herunterfahren) wird toleriert.
    /// </summary>
    private void PostToUi(SendOrPostCallback callback)
    {
        var context = _uiContext;
        if (context is null)
        {
            callback(null);
            return;
        }

        try
        {
            context.Post(callback, null);
        }
        catch
        {
            // UI nimmt nichts mehr entgegen → Benachrichtigung entfällt.
        }
    }

    private void PostStateChanged() => PostToUi(_ => StateChanged?.Invoke());

    private void PostEmergencyStopTriggered() => PostToUi(_ => EmergencyStopTriggered?.Invoke());
}
