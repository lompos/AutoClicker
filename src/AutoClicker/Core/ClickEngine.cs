using System.Diagnostics;
using System.Threading;
using AutoClicker.Input;
using AutoClicker.Native;

namespace AutoClicker.Core;

/// <summary>
/// Grund, warum eine Klick-Sitzung der <see cref="ClickEngine"/> geendet hat
/// (Parameter des <see cref="ClickEngine.Stopped"/>-Events).
/// </summary>
public enum EngineStopReason
{
    /// <summary>Normal beendet: <see cref="ClickEngine.Stop"/> (Not-Aus, Schalter AUS, Auslöser losgelassen …).</summary>
    Requested,

    /// <summary>Die eingestellte Klick-Anzahl (<see cref="ClickerProfile.RepeatCount"/>) wurde erreicht.</summary>
    CountReached,

    /// <summary>Unerwartete Ausnahme in der Klick-Schleife; es wurde nichts gedrückt zurückgelassen.</summary>
    Error,
}

/// <summary>
/// Die Klick-Schleife des AutoClickers (Spezifikation, Punkte 6, 8, 9, 10, 11).
///
/// EIN dauerhafter Hintergrund-Thread ("ClickEngine") wartet auf ein Signal und klickt das
/// Profil, das <see cref="Start"/> kopiert hat. Es läuft nie eine zweite Klick-Schleife;
/// <see cref="Start"/> direkt nach <see cref="Stop"/> funktioniert sofort.
///
/// Timing: erster Klick sofort, danach feste Zielzeitpunkte per <see cref="Stopwatch"/>
/// (kein Drift; bei Zufallsabweichung wird pro Zyklus neu geplant). Warten in
/// <c>Sleep(1)</c>-Brocken, die letzten ~2 ms als SpinWait/Thread.Yield, damit ein Stopp
/// nach ca. 1–2 ms wirkt. Während des Klickens erhöht <c>timeBeginPeriod(1)</c> die
/// Timer-Auflösung, beim Sessionende <c>timeEndPeriod(1)</c> (Spezifikation, Punkt 9).
///
/// Nichts bleibt hängen: jeder Klick ist ein Down/Up-Paar mit finally-Block; zusätzlich
/// lässt <see cref="ReleaseAll"/> synchron alles Gedrückte los (Spezifikation, Punkt 6).
/// Klicks über dem eigenen Fenster bzw. bei Vordergrund des eigenen Fensters werden
/// übersprungen und zählen nicht (Spezifikation, Punkt 8); bei fester Position wird die Maus
/// dorthin gesetzt, dort geprüft und danach zur alten Position zurückbewegt
/// (Spezifikation, Punkt 10). Mausrad-Ziele senden Rasten statt Down/Up (Spezifikation, Punkt 11).
///
/// Thread-Safety: <see cref="Start"/>, <see cref="Stop"/> und <see cref="ReleaseAll"/> sind
/// nicht blockierend im Sinne langer Sperrzeiten und dürfen auch aus dem Hook-Callback
/// (Hook-Thread!) aufgerufen werden. <see cref="Started"/> und <see cref="Stopped"/> laufen
/// auf dem Engine-Thread; Ausnahmen daraus fängt die Engine. Der Engine-Thread selbst kann
/// nie sterben (äußerer Loop: warten → klicken → wieder warten).
/// </summary>
public sealed class ClickEngine : IDisposable
{
    /// <summary>Obergrenze der Haltedauer zwischen Down und Up in ms (effektiv: min(10, Intervall/2)).</summary>
    private const double MaxHoldMs = 10;

    /// <summary>Geplanter Abstand der beiden Klicks (auch der beiden Mausrad-Rasten) eines Doppelklicks in ms (effektiv: min(30, Intervall/4)).</summary>
    private const double DoubleClickGapMs = 30;

    /// <summary>Ab dieser Restzeit (ms) vor dem Zielzeitpunkt wird nicht mehr geschlafen, sondern gespint.</summary>
    private const double FinalSpinMs = 2;

    /// <summary>
    /// Eigenes Fenster-Handle (MainWindow). Maus-Klicks werden übersprungen, wenn die
    /// Klickposition über diesem Fenster liegt; Tastatur-Klicks, wenn es den Vordergrund hat
    /// (Spezifikation, Punkt 8). <see cref="IntPtr.Zero"/> (noch nicht gesetzt) → nie überspringen.
    /// Wird nur von der UI gesetzt und vom Engine-Thread gelesen; ein IntPtr-Lesen/Schreiben
    /// ist auf x64 atomar.
    /// </summary>
    public IntPtr OwnWindowHandle { get; set; }

    /// <summary>Wird auf dem Engine-Thread ausgelöst, sobald eine Klick-Sitzung beginnt.</summary>
    public event Action? Started;

    /// <summary>
    /// Wird auf dem Engine-Thread ausgelöst, sobald eine Klick-Sitzung endet. Fehlt, wenn der
    /// Stopp die Sitzung schon vor dem ersten Klick beendete oder wenn über <see cref="Dispose"/>
    /// beendet wurde.
    /// </summary>
    public event Action<EngineStopReason>? Stopped;

    // ---------------------------------------------------------------------------
    // Signale und Status
    // ---------------------------------------------------------------------------

    // Signal "Klick-Sitzung angefordert". Wird erst zurückgesetzt, wenn der Worker die Sitzung
    // unter _stateLock abgeholt hat → ein Start direkt nach Stop verliert kein Signal.
    private readonly ManualResetEventSlim _start = new(initialState: false);

    // Schutz für Start-/Stop-/Dispose-Sitzungszustand. Wird NIE gehalten, während geklickt,
    // gewartet oder ein Event ausgelöst wird → Stop() und ReleaseAll() warten höchstens
    // Mikrosekunden und sind damit auch im Hook-Callback sicher.
    private readonly object _stateLock = new();

    // true = es darf keine neue Sitzung mehr beginnen; der Engine-Thread beendet sich beim
    // nächsten Aufwachen endgültig (wird von Dispose gesetzt).
    private volatile bool _exit;

    // true, solange eine Klick-Sitzung läuft (auch in der kurzen Phase zwischen Start und
    // dem Aufwachen des Workers). volatile, damit Stop() ohne Sperre schnell prüfen kann;
    // geschrieben wird ausschließlich unter _stateLock.
    private volatile bool _isRunning;

    // Stopp-Signal an die laufende Sitzung. Die wartende Schleife liest es volatile, damit
    // Stop() es innerhalb von ~1–2 ms erreicht. Start() setzt es unter _stateLock zurück.
    private volatile bool _stopRequested;

    // Klicks seit dem letzten Start (Doppelklick = 1). Interlocked für sicher lesende UI.
    private long _clickCount;

    // ---------------------------------------------------------------------------
    // Sitzungszustand (nur unter _stateLock gelesen/geschrieben)
    // ---------------------------------------------------------------------------

    // Kopie des von Start übergebenen Profils: genau EIN Snapshot-Feld, atomarer Zugriff per
    // Sperre. Der Worker holt den Snapshot beim Sitzungsbeginn ab (setzt das Feld auf null),
    // damit nach dem Ende nie ein altes Profil übrig bleibt.
    private ClickerProfile? _snapshot;

    private bool _disposed;

    // Der eine dauerhafte Engine-Thread (IsBackground, Name "ClickEngine"); wird beim ersten
    // Start erzeugt und lebt bis _exit.
    private Thread? _thread;

    // ---------------------------------------------------------------------------
    // Gedrückte Eingaben der Engine (Spezifikation, Punkt 6)
    // ---------------------------------------------------------------------------

    // Alle Eingaben, die DIESE Engine gerade gedrückt hält. Geschützt durch _pressedLock,
    // damit ReleaseAll von jedem Thread aus synchron und sicher ist. Mausrad gehört nie dazu
    // (eine Raste ist ein Moment-Ereignis ohne Down/Up-Zustand).
    private readonly HashSet<InputKey> _pressed = new();
    private readonly object _pressedLock = new();

    // Wird ausschließlich vom Engine-Thread benutzt → keine Sperre nötig.
    private readonly Random _random = new();

    /// <summary>true, solange eine Klick-Sitzung läuft.</summary>
    public bool IsRunning => _isRunning;

    /// <summary>Klicks seit dem letzten Start (Doppelklick zählt als EIN Klick; übersprungene Klicks zählen nicht).</summary>
    public long ClickCount => Interlocked.Read(ref _clickCount);

    // ---------------------------------------------------------------------------
    // Öffentliche Signale
    // ---------------------------------------------------------------------------

    /// <summary>
    /// Startet eine Klick-Sitzung mit einer KOPIE des Profils: erster Klick sofort, danach im
    /// Intervall. Läuft bereits eine Sitzung, wird der Aufruf ignoriert; nach einem Stopp ist
    /// der Start sofort wieder möglich. Blockiert nicht: es wird nur das Profil kopiert, die
    /// Signale gesetzt und der Engine-Thread geweckt (beim ersten Aufruf erzeugt und gestartet).
    /// Nach <see cref="Dispose"/>: <see cref="ObjectDisposedException"/>.
    /// </summary>
    public void Start(ClickerProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);

        lock (_stateLock)
        {
            if (_disposed)
                throw new ObjectDisposedException(nameof(ClickEngine));
            if (_exit || _isRunning)
                return; // läuft schon (oder Dispose) → ignorieren

            _snapshot = profile.Clone();
            Interlocked.Exchange(ref _clickCount, 0);
            _stopRequested = false;
            _isRunning = true;

            try
            {
                if (_thread is null)
                {
                    var thread = new Thread(WorkerLoop)
                    {
                        IsBackground = true,
                        Name = "ClickEngine",
                    };
                    _thread = thread;
                    try
                    {
                        thread.Start(); // neu erzeugter Thread muss SOFORT gestartet werden
                    }
                    catch
                    {
                        _thread = null; // Start fehlgeschlagen → kein toter Thread-Zeiger im Feld
                        throw;
                    }
                }

                // Weck-Signal erst setzen, wenn der Thread auf jeden Fall existiert und läuft.
                _start.Set();
            }
            catch
            {
                // Konnte der Thread nicht erzeugt oder gestartet werden → sauberen Zustand
                // zurücklassen, damit Start() erneut versucht werden kann.
                _snapshot = null;
                _isRunning = false;
                throw;
            }
        }
    }

    /// <summary>
    /// Beendet eine laufende Sitzung, indem NUR das Stopp-Signal gesetzt wird; kehrt sofort
    /// zurück und ist damit ausdrücklich aus dem Hook-Callback aufrufbar. Gedrücktes lässt der
    /// Engine-Thread in seinen finally-Blöcken los (spätestens nach ~1–2 ms); wer es sofort
    /// synchron will, ruft danach <see cref="ReleaseAll"/> auf. Kein Effekt, wenn gerade
    /// nichts läuft.
    /// </summary>
    public void Stop()
    {
        if (!_isRunning)
            return;

        lock (_stateLock)
        {
            if (_isRunning)
                _stopRequested = true;
        }
    }

    /// <summary>
    /// Lässt SYNCHRON alles los, was diese Engine gerade gedrückt hält (Not-Aus, Programmende).
    /// Von jedem Thread aufrufbar, auch parallel zum Engine-Thread: Jeder Down-Austausch läuft
    /// unter derselben Sperre, und jede Eingabe wird genau einmal aus der Menge entfernt →
    /// doppelte Release-Ereignisse sind ausgeschlossen. Eine laufende Sitzung bricht am
    /// nächsten Prüfpunkt ab.
    /// </summary>
    public void ReleaseAll()
    {
        lock (_pressedLock)
        {
            if (_pressed.Count == 0)
                return;

            foreach (var key in _pressed)
            {
                try
                {
                    InputSender.Release(key);
                }
                catch
                {
                    // Ein Release darf niemals abbrechen – sonst bliebe Rest hängen.
                }
            }

            _pressed.Clear();
        }
    }

    /// <summary>
    /// Beendet alles endgültig: Stopp-Signal setzen, wartenden Thread aufwecken, Engine-Thread
    /// beenden und alles Gedrückte garantiert synchron loslassen. Danach kann keine Eingabe
    /// mehr gesendet werden; <see cref="Stopped"/> wird nicht ausgelöst. Mehrfachaufruf ist
    /// erlaubt.
    /// </summary>
    public void Dispose()
    {
        Thread? thread;
        lock (_stateLock)
        {
            _disposed = true;
            _exit = true;
            if (_isRunning)
            {
                _stopRequested = true;
                _isRunning = false;
            }
            _snapshot = null;
            _start.Set(); // damit ein wartender Worker aufwacht und sich beendet
            thread = _thread;
        }

        ReleaseAll(); // sofort: es bleibt nichts gedrückt

        if (thread is not null)
        {
            // Join AUSSERHALB der Sperre; der Worker hält _stateLock nur für Mikrosekunden-
            // Arbeit, daher kann das nicht hängen. Der Thread ist zusätzlich IsBackground.
            try
            {
                thread.Join(TimeSpan.FromSeconds(2));
            }
            catch
            {
                // Join-Fehler verhindern nicht das letzte ReleaseAll unten.
            }
        }

        // Sicherheitsnetz: falls der Worker genau nach dem ersten ReleaseAll noch einen Down
        // gesendet hat und nicht mehr regulär losgelassen hätte, ist er jetzt beendet.
        ReleaseAll();
    }

    // ---------------------------------------------------------------------------
    // Engine-Thread
    // ---------------------------------------------------------------------------

    /// <summary>
    /// Äußerer Loop des Engine-Threads: warten → Sitzung abholen → klicken → wieder warten.
    /// Er endet nur, wenn <see cref="_exit"/> gesetzt ist; kein Fehler und keine Sitzung kann
    /// ihn beenden.
    /// </summary>
    private void WorkerLoop()
    {
        while (true)
        {
            _start.Wait(Timeout.Infinite);
            if (_exit)
                return;

            // Sitzung atomar abholen: Snapshot sichern, Signal zurücksetzen – alles unter
            // _stateLock, damit Start/Stop/Dispose nie zwischen Prüfen und Übernehmen greifen.
            ClickerProfile? profile;
            bool cancelled;
            lock (_stateLock)
            {
                profile = _snapshot;
                _snapshot = null;
                _start.Reset();
                cancelled = _exit || !_isRunning || profile is null || _stopRequested;
                if (cancelled)
                    _isRunning = false;
            }

            if (cancelled)
            {
                // Stop schon vor dem Aufwachen → Sitzung ohne Klicks und ohne Events.
                // Dispose könnte sein Set hier "verloren" haben → vor dem Warten auf Exit prüfen.
                if (_exit)
                    return;
                continue;
            }

            RunSession(profile!);

            if (_exit)
                return;
        }
    }

    /// <summary>
    /// Führt genau eine Klick-Sitzung aus (nur auf dem Engine-Thread). Ausnahmen werden
    /// abgefangen (ReleaseAll + <see cref="EngineStopReason.Error"/>); der Thread lebt weiter.
    /// </summary>
    private void RunSession(ClickerProfile profile)
    {
        var stopwatch = Stopwatch.StartNew();
        double baseIntervalMs = Math.Max(1, profile.IntervalMs); // mindestens 1 ms (Spezifikation, Punkt 8)
        long limit = profile.RepeatMode == RepeatMode.Count ? Math.Max(1, profile.RepeatCount) : long.MaxValue;
        double nextTargetMs = 0; // fester Zielzeitpunkt: 0 → erster Klick sofort, danach kein Drift
        var reason = EngineStopReason.Requested;
        bool startedFired = false;

        try
        {
            NativeMethods.timeBeginPeriod(1); // 1-ms-Timer-Auflösung nur während des Klickens

            RaiseStarted();
            startedFired = true;

            while (!_stopRequested)
            {
                // Bis zum Zielzeitpunkt warten; Stop() bewirkt hier ein Ende binnen ~1–2 ms.
                if (!WaitUntil(stopwatch, nextTargetMs))
                    break;

                // Intervall dieses Zyklus (bei Zufall pro Zyklus neu geplant); bestimmt Klick-
                // abstand, Haltedauer und Doppelklick-Abstand.
                double intervalMs = NextIntervalMs(profile, baseIntervalMs);

                if (ExecuteClick(profile, intervalMs, stopwatch))
                {
                    // Übersprungene Klicks (eigenes Fenster) zählen nicht (Spezifikation, Punkt 8).
                    long count = Interlocked.Increment(ref _clickCount);

                    if (count >= limit)
                    {
                        reason = EngineStopReason.CountReached;
                        break;
                    }
                }

                nextTargetMs += intervalMs; // nächster fester Zielzeitpunkt
            }
        }
        catch
        {
            ReleaseAll(); // nie etwas gedrückt zurücklassen
            reason = EngineStopReason.Error;
        }
        finally
        {
            try
            {
                NativeMethods.timeEndPeriod(1);
            }
            catch
            {
                // darf das saubere Beenden der Sitzung nicht verhindern
            }

            ReleaseAll(); // auch für die regulären Endwege (Stopp, Anzahl erreicht)

            // IsRunning ZUERST zurücknehmen (unter der Sperre), bevor das Stopped-Event
            // ausgelöst wird: Ein Start "direkt nach Stop" sieht so nie eine Sitzung, die noch
            // als laufend gilt, und ein parallel laufendes Stop() geht ins Leere, statt einen
            // Stopp-Signal für die nächste Sitzung zu hinterlassen.
            lock (_stateLock)
            {
                _isRunning = false;
            }
        }

        // Kein Event, wenn der Stopp die Sitzung vor dem allerersten Klick beendete.
        if (startedFired)
        {
            RaiseStopped(reason);
        }
    }

    /// <summary>
    /// Ein Zyklus: erst überspringen prüfen (eigenes Fenster), bei fester Position Maus
    /// hinstellen, klicken und im finally garantiert zurücksetzen (Spezifikation, Punkte 8/10).
    /// Rückgabe false = Klick übersprungen – übersprungene Klicks zählen nicht.
    /// </summary>
    private bool ExecuteClick(ClickerProfile profile, double intervalMs, Stopwatch stopwatch)
    {
        InputKey target = profile.Target;
        double holdMs = Math.Min(MaxHoldMs, intervalMs / 2);

        if (target.IsWheel || target.IsMouseButton)
        {
            // Mausziel (Maustaste ODER Mausrad): Klickposition darf nicht über dem eigenen
            // Fenster liegen (WindowFromPoint → GetAncestor(GA_ROOT), Spezifikation, Punkt 8).
            if (profile.PositionMode == PositionMode.Fixed)
            {
                (int oldX, int oldY) = InputSender.GetCursor();
                InputSender.MoveTo(profile.FixedX, profile.FixedY);
                try
                {
                    if (IsPointOverOwnWindow(profile.FixedX, profile.FixedY))
                        return false;

                    PerformClick(profile, target, intervalMs, holdMs, stopwatch);
                    return true;
                }
                finally
                {
                    InputSender.MoveTo(oldX, oldY); // alte Position wiederherstellen
                }
            }
            else
            {
                (int x, int y) = InputSender.GetCursor();
                if (IsPointOverOwnWindow(x, y))
                    return false;

                PerformClick(profile, target, intervalMs, holdMs, stopwatch);
                return true;
            }
        }

        // Tastatur-Ziel: eigenes Fenster im Vordergrund → überspringen (Spezifikation, Punkt 8).
        if (IsOwnWindowForeground())
            return false;

        PerformClick(profile, target, intervalMs, holdMs, stopwatch);
        return true;
    }

    /// <summary>
    /// Führt die Klick-Einheit aus: einfacher Klick, Doppelklick (zweite Down-Phase im
    /// Abstand min(30 ms, Intervall/4), zählt als EIN Klick) oder Mausrad-Rasten. Jeder Down
    /// endet garantiert in einem Up (finally), auch bei Stopp, Fehler oder ReleaseAll
    /// (Spezifikation, Punkte 6/9/11).
    /// </summary>
    private void PerformClick(ClickerProfile profile, InputKey target, double intervalMs, double holdMs, Stopwatch stopwatch)
    {
        bool doubleClick = profile.ClickType == ClickType.Double;

        if (target.IsWheel)
        {
            // Mausrad: eine Raste pro Klick, kein Press/Release (Spezifikation, Punkt 11).
            double firstMs = stopwatch.Elapsed.TotalMilliseconds;
            InputSender.WheelNotch(target);

            if (!doubleClick)
                return;

            double gapMs = Math.Min(DoubleClickGapMs, intervalMs / 4);
            if (!WaitUntil(stopwatch, firstMs + gapMs))
                return;

            InputSender.WheelNotch(target);
            return;
        }

        double pressMs = stopwatch.Elapsed.TotalMilliseconds;
        PressTracked(target);
        try
        {
            if (!WaitFor(stopwatch, holdMs))
                return; // Stopp gewünscht → Release passiert im finally

            ReleaseTracked(target);

            if (!doubleClick)
                return;

            // Zweiter Down im Abstand min(30 ms, Intervall/4) ab dem ersten Down; liegt der
            // Zeitpunkt schon in der Vergangenheit (sehr kurze Intervalle), folgt er sofort
            // nach dem ersten Up.
            double gapMs = Math.Min(DoubleClickGapMs, intervalMs / 4);
            if (!WaitUntil(stopwatch, pressMs + gapMs))
                return;

            PressTracked(target);
            try
            {
                WaitFor(stopwatch, holdMs); // Rückgabe egal: das finally released in jedem Fall
            }
            finally
            {
                ReleaseTracked(target);
            }
        }
        finally
        {
            ReleaseTracked(target); // idempotent: released nur, wenn noch gedrückt
        }
    }

    // ---------------------------------------------------------------------------
    // Down/Up-Buchhaltung (alles unter _pressedLock, siehe ReleaseAll)
    // ---------------------------------------------------------------------------

    /// <summary>Sendet Down und merkt die Eingabe als gedrückt (alles unter einer Sperre).</summary>
    private void PressTracked(InputKey key)
    {
        lock (_pressedLock)
        {
            InputSender.Press(key);
            _pressed.Add(key);
        }
    }

    /// <summary>Sendet Up genau dann, wenn die Eingabe noch als gedrückt geführt wird (kein doppeltes Up).</summary>
    private void ReleaseTracked(InputKey key)
    {
        bool wasPressed;
        lock (_pressedLock)
        {
            wasPressed = _pressed.Remove(key);
        }

        if (wasPressed)
        {
            InputSender.Release(key);
        }
    }

    // ---------------------------------------------------------------------------
    // Fenster-Checks (Spezifikation, Punkt 8)
    // ---------------------------------------------------------------------------

    /// <summary>true, wenn der Bildschirmpunkt (echte Pixel) zum eigenen Fenster gehört.</summary>
    private bool IsPointOverOwnWindow(int x, int y)
    {
        IntPtr own = OwnWindowHandle;
        if (own == IntPtr.Zero)
            return false; // ohne eigenes Fenster wird nie übersprungen

        var pt = new NativeMethods.POINT { X = x, Y = y };
        IntPtr hwnd = NativeMethods.WindowFromPoint(pt);
        return NativeMethods.GetAncestor(hwnd, NativeMethods.GA_ROOT) == own;
    }

    /// <summary>true, wenn das eigene Fenster den Vordergrund hat.</summary>
    private bool IsOwnWindowForeground()
    {
        IntPtr own = OwnWindowHandle;
        if (own == IntPtr.Zero)
            return false;

        return NativeMethods.GetForegroundWindow() == own;
    }

    // ---------------------------------------------------------------------------
    // Warten und Planen (Spezifikation, Punkt 9)
    // ---------------------------------------------------------------------------

    /// <summary>
    /// Plant das Intervall des nächsten Zyklus: gleichverteilte Abweichung von ±RandomizePercent %,
    /// wenn Zufall aktiv ist (Spezifikation, Punkt 9); mindestens 1 ms.
    /// </summary>
    private double NextIntervalMs(ClickerProfile profile, double baseIntervalMs)
    {
        if (!profile.RandomizeEnabled || profile.RandomizePercent <= 0)
            return baseIntervalMs;

        double factor = 1 + ((_random.NextDouble() * 2) - 1) * (profile.RandomizePercent / 100.0);
        return Math.Max(1, baseIntervalMs * factor);
    }

    /// <summary>Wartet <paramref name="durationMs"/> ab JETZT; false bei Stopp-Wunsch.</summary>
    private bool WaitFor(Stopwatch stopwatch, double durationMs) =>
        WaitUntil(stopwatch, stopwatch.Elapsed.TotalMilliseconds + durationMs);

    /// <summary>
    /// Wartet bis zum absoluten Zielzeitpunkt <paramref name="targetMs"/> (Millisekunden seit
    /// Start der Sitzungs-Stopwatch); liegt der Zeitpunkt in der Vergangenheit, kommt sie
    /// sofort zurück. Schläft in Sleep(1)-Brocken (max. 50 ms pro Schritt) und spint die
    /// letzten ~2 ms per SpinWait/Thread.Yield → präzise Landung und Stopp-Wirkung in ~1–2 ms.
    /// Rückgabe false, wenn <see cref="_stopRequested"/> beim Warten gesetzt ist.
    /// </summary>
    private bool WaitUntil(Stopwatch stopwatch, double targetMs)
    {
        while (true)
        {
            if (_stopRequested)
                return false;

            double remainingMs = targetMs - stopwatch.Elapsed.TotalMilliseconds;
            if (remainingMs <= 0)
                return true;

            if (remainingMs > FinalSpinMs)
            {
                // Sleep(1)-Brocken bis in den Nahbereich des Zielzeitpunkts: ein Stopp wirkt so
                // binnen ~1–2 ms (Spezifikation, Punkt 8/9 – timeBeginPeriod(1) macht Sleep(1)
                // während der Sitzung tatsächlich ~1 ms genau).
                Thread.Sleep(1);
                continue;
            }

            // letzte ~1–2 ms: drehen statt schlafen
            Thread.SpinWait(64);
            Thread.Yield();
        }
    }

    // ---------------------------------------------------------------------------
    // Events (Ausnahmen von Handlern dürfen die Engine nicht töten)
    // ---------------------------------------------------------------------------

    private void RaiseStarted()
    {
        try
        {
            Started?.Invoke();
        }
        catch
        {
            // Event-Handler dürfen die Klick-Sitzung nicht beenden.
        }
    }

    private void RaiseStopped(EngineStopReason reason)
    {
        try
        {
            Stopped?.Invoke(reason);
        }
        catch
        {
            // dito
        }
    }
}
