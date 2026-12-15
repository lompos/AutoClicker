using System.Runtime.InteropServices;
using AutoClicker.Native;

namespace AutoClicker.Input;

/// <summary>
/// Liest Tastatur- und Mauseingaben global über die beiden Low-Level-Hooks
/// <c>WH_KEYBOARD_LL</c> und <c>WH_MOUSE_LL</c>. Beide Hooks laufen auf einem eigenen
/// Hintergrund-Thread mit eigener <see cref="NativeMethods.GetMessage"/>-Nachrichtenschleife,
/// damit der UI-Thread frei bleibt (Spezifikation, Punkt 8).
/// <see cref="Handler"/> wird SYNCHRON im Hook-Callback aufgerufen und muss extrem schnell sein.
/// Eigene, per SendInput markierte Eingaben (<see cref="NativeMethods.InjectionMarker"/>)
/// werden nie ausgewertet, aber normal weitergereicht (Spezifikation, Punkt 5).
/// </summary>
public sealed class InputHook : IDisposable
{
    /// <summary>Gesamtwartezeit für das saubere Beenden des Hook-Threads bei <see cref="Dispose"/>.</summary>
    private const int ShutdownTimeoutMs = 1000;

    // Schützt Start-/Dispose-Zustand. Der Hook-Thread selbst nimmt diese Sperre nie.
    private readonly object _startLock = new();

    // Der Hook-Thread signalisiert: "beide Hooks installiert" ODER "Installation fehlgeschlagen".
    private readonly ManualResetEventSlim _installed = new(initialState: false);
    // Der Hook-Thread signalisiert: "Hooks ausgehängt, Thread beendet sich gleich".
    private readonly ManualResetEventSlim _removed = new(initialState: false);

    // Die Delegates MÜSSEN als Felder leben, solange die Hooks eingehängt sind:
    // sonst sammelt der GC sie ein und Windows ruft in toten Speicher → Absturz (Spezifikation, Punkt 8).
    private NativeMethods.LowLevelHookProc? _keyboardProc;
    private NativeMethods.LowLevelHookProc? _mouseProc;

    // Hook-Handles: werden nur vom Hook-Thread gesetzt/geändert.
    private IntPtr _keyboardHook;
    private IntPtr _mouseHook;

    private Thread? _thread;

    // Thread-ID des Hook-Threads (für PostThreadMessage mit WM_QUIT). volatile:
    // geschrieben vom Hook-Thread, gelesen von Dispose. 0 = Hook-Thread pumpt noch nicht.
    private volatile uint _hookThreadId;

    // Vom Hook-Thread vor dem Signalisieren von _installed gesetzt; Start() wirft sie weiter.
    private Exception? _startError;

    // Tastatur-Autorepeat (Spezifikation, Punkt 4): alle aktuell gedrückten VK-Codes.
    // Wird ausschließlich vom Hook-Thread verwendet (beide Callbacks laufen dort) → keine Sperre nötig.
    private readonly HashSet<uint> _pressedKeys = new();

    private bool _started;
    private bool _disposed;

    /// <summary>
    /// Wird synchron im Hook-Callback (Hook-Thread!) für jede ausgewertete Eingabe aufgerufen.
    /// Rückgabe true = Ereignis schlucken (andere Anwendungen erhalten es nicht mehr).
    /// Ist der Handler null oder wirft er eine Ausnahme, wird das Ereignis NICHT geschluckt,
    /// sondern normal weitergereicht.
    /// </summary>
    public Func<InputEvent, bool>? Handler { get; set; }

    /// <summary>
    /// Startet den Hook-Thread und wartet, bis beide Hooks installiert sind.
    /// Nach erfolgreichem Start werden weitere Aufrufe ignoriert. Schlug die Installation fehl,
    /// wird die Fehler-Exception (mit Win32-Fehlercode) geworfen und Start kann erneut versucht
    /// werden. Nach <see cref="Dispose"/>: <see cref="ObjectDisposedException"/>.
    /// </summary>
    public void Start()
    {
        lock (_startLock)
        {
            if (_disposed)
                throw new ObjectDisposedException(nameof(InputHook));
            if (_started)
                return;

            // Delegates vor dem Thread-Start als Felder anlegen (siehe Feld-Kommentar).
            _keyboardProc = KeyboardHookProc;
            _mouseProc = MouseHookProc;
            _startError = null;
            _installed.Reset();

            var thread = new Thread(HookThreadMain)
            {
                IsBackground = true,
                Name = "InputHook",
            };
            _thread = thread;
            try
            {
                thread.Start();
            }
            catch
            {
                // Thread konnte nicht gestartet werden → zurücksetzen, damit Start() erneut
                // versucht werden kann.
                _thread = null;
                throw;
            }

            // Warten, bis der Hook-Thread das Installationsergebnis meldet.
            _installed.Wait();
            if (_startError is not null)
            {
                // alten Hook-Thread vollständig beenden lassen, bevor ein neuer Versuch
                // dieselben Events/Handles wieder verwendet (dauert im Fehlerfall nur einen Moment).
                thread.Join(ShutdownTimeoutMs);
                _started = false;
                _thread = null;
                throw _startError;
            }
            _started = true;
        }
    }

    /// <summary>
    /// Beendet den Hook: postet WM_QUIT an die Nachrichtenschleife des Hook-Threads, dieser
    /// hängt beide Hooks selbst aus und beendet sich. Mehrfacher Aufruf ist erlaubt, ebenso
    /// Aufruf ohne vorheriges <see cref="Start"/>. Gesamtwartezeit maximal ~1 s; der Thread
    /// ist ohnehin ein Hintergrund-Thread und blockiert das Programmende nicht.
    /// </summary>
    public void Dispose()
    {
        lock (_startLock)
        {
            if (_disposed)
                return;
            _disposed = true;
        }

        var thread = _thread;
        uint threadId = _hookThreadId;
        if (thread is null || threadId == 0)
            return; // Hook-Thread lief nie (vollständig) → nichts zu beenden

        // Nachrichtenschleife aufwecken → Schleife endet → Hooks werden im Hook-Thread ausgehängt.
        NativeMethods.PostThreadMessage(threadId, (uint)NativeMethods.WM_QUIT, IntPtr.Zero, IntPtr.Zero);

        // Erst auf das Aushängen der Hooks warten (der übliche Teil), dann auf das Thread-Ende;
        // zusammen höchstens ShutdownTimeoutMs (1 s).
        _removed.Wait(ShutdownTimeoutMs * 3 / 4);
        thread.Join(ShutdownTimeoutMs / 4);
    }

    // ---------------------------------------------------------------------------
    // Hook-Thread
    // ---------------------------------------------------------------------------

    /// <summary>
    /// Arbeitsmethode des Hook-Threads: beide Hooks installieren (Low-Level-Hooks müssen auf
    /// dem Thread installiert sein, der die Nachrichtenschleife betreibt), Nachrichten pumpen,
    /// bis WM_QUIT (von Dispose) oder ein Fehler kommt, dann im Hook-Thread aushängen.
    /// </summary>
    private void HookThreadMain()
    {
        try
        {
            if (InstallHooks())
            {
                // Die Hook-Callbacks ruft das System, solange der Thread in GetMessage wartet.
                // Wir erhalten hier nur Thread-Nachrichten (WM_QUIT) → kein Translate/Dispatch nötig.
                // Rückgabe: >0 = Nachricht, 0 = WM_QUIT, -1 = Fehler.
                while (NativeMethods.GetMessage(out _, IntPtr.Zero, 0, 0) > 0)
                {
                }
            }
        }
        catch (Exception ex)
        {
            // Unerwarteter Fehler: an Start() übergeben (bzw. ignorieren, wenn Start schon durch ist).
            _startError = ex;
        }
        finally
        {
            // Aushängen immer im Hook-Thread selbst (Windows-Vorgabe) – auch nach Installationsfehler.
            if (_mouseHook != IntPtr.Zero)
            {
                NativeMethods.UnhookWindowsHookEx(_mouseHook);
                _mouseHook = IntPtr.Zero;
            }
            if (_keyboardHook != IntPtr.Zero)
            {
                NativeMethods.UnhookWindowsHookEx(_keyboardHook);
                _keyboardHook = IntPtr.Zero;
            }
            _pressedKeys.Clear();

            _installed.Set(); // Sicherheitsnetz, falls die Exception vor dem Erfolgssignal kam
            _removed.Set();   // Dispose darf sauber joinen
        }
    }

    /// <summary>
    /// Installiert Tastatur- und Maus-Hook auf dem aktuellen Thread.
    /// Schlägt einer fehl, wird der andere sofort wieder ausgehängt und Start()
    /// erfährt den Fehler inklusive Win32-Fehlercode.
    /// </summary>
    private bool InstallHooks()
    {
        // Für Low-Level-Hooks: Modulhandle des eigenen Prozesses, dwThreadId = 0 (global).
        IntPtr hModule = NativeMethods.GetModuleHandle(null);

        _keyboardHook = NativeMethods.SetWindowsHookEx(NativeMethods.WH_KEYBOARD_LL, _keyboardProc!, hModule, 0);
        if (_keyboardHook == IntPtr.Zero)
        {
            FailInstall($"WH_KEYBOARD_LL konnte nicht installiert werden (Win32-Fehler {Marshal.GetLastWin32Error()}).");
            return false;
        }

        _mouseHook = NativeMethods.SetWindowsHookEx(NativeMethods.WH_MOUSE_LL, _mouseProc!, hModule, 0);
        if (_mouseHook == IntPtr.Zero)
        {
            int error = Marshal.GetLastWin32Error();
            NativeMethods.UnhookWindowsHookEx(_keyboardHook);
            _keyboardHook = IntPtr.Zero;
            FailInstall($"WH_MOUSE_LL konnte nicht installiert werden (Win32-Fehler {error}).");
            return false;
        }

        _hookThreadId = NativeMethods.GetCurrentThreadId();
        _installed.Set(); // Start() darf weiterlaufen
        return true;
    }

    /// <summary>Merkt den Installationsfehler vor und gibt Start() frei.</summary>
    private void FailInstall(string message)
    {
        _startError = new InvalidOperationException(message);
        _installed.Set();
    }

    // ---------------------------------------------------------------------------
    // Hook-Callbacks (müssen extrem schnell sein – keine Blocker, kein Dispatcher)
    // ---------------------------------------------------------------------------

    /// <summary>Tastatur-Callback: Down/Up inkl. SYS-Nachrichten, mit Autorepeat-Erkennung.</summary>
    private IntPtr KeyboardHookProc(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            var info = Marshal.PtrToStructure<NativeMethods.KBDLLHOOKSTRUCT>(lParam);

            // Eigene Eingaben (vom InputSender markiert): nicht auswerten, aber weiterreichen.
            // nuint-Vergleich, weil dwExtraInfo ein Pointer-Typ ist (vorzeichenlos).
            if ((nuint)info.dwExtraInfo != NativeMethods.InjectionMarker)
            {
                int msg = (int)wParam;
                bool isDown = msg is NativeMethods.WM_KEYDOWN or NativeMethods.WM_SYSKEYDOWN;
                bool isUp = msg is NativeMethods.WM_KEYUP or NativeMethods.WM_SYSKEYUP;

                if (isDown || isUp)
                {
                    // Autorepeat: wiederholter KeyDown ohne KeyUp dazwischen → IsRepeat.
                    // Add liefert false, wenn der VK-Code schon im Set war.
                    bool isRepeat = isDown && !_pressedKeys.Add(info.vkCode);
                    if (isUp)
                        _pressedKeys.Remove(info.vkCode);

                    // Tastatur-Nachrichten tragen keine Koordinaten → aktuelle Cursorposition.
                    NativeMethods.GetCursorPos(out NativeMethods.POINT pt);

                    if (Dispatch(new InputEvent(InputKey.Keyboard((int)info.vkCode), isDown, isRepeat, pt.X, pt.Y)))
                        return (IntPtr)1; // Handler hat das Ereignis geschluckt
                }
            }
        }

        return NativeMethods.CallNextHookEx(_keyboardHook, nCode, wParam, lParam);
    }

    /// <summary>Maus-Callback: Button Down/Up/DBLCLK, X-Buttons und beide Rad-Richtungen.</summary>
    private IntPtr MouseHookProc(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            int msg = (int)wParam;

            // Schneller Weg: Mausbewegungen sind mit Abstand die häufigste Nachricht und werden
            // nie ausgewertet → sofort durchreichen (die Marke muss dafür nicht geprüft werden).
            // Ergebnis identisch zur Reihenfolge "erst Marke, dann Move".
            if (msg != NativeMethods.WM_MOUSEMOVE)
            {
                var info = Marshal.PtrToStructure<NativeMethods.MSLLHOOKSTRUCT>(lParam);

                // Eigene Eingaben: nicht auswerten, aber weiterreichen.
                if ((nuint)info.dwExtraInfo != NativeMethods.InjectionMarker)
                {
                    InputEvent? mapped = MapMouseEvent(msg, info);
                    if (mapped is { } ev && Dispatch(in ev))
                        return (IntPtr)1; // Handler hat das Ereignis geschluckt
                }
            }
        }

        return NativeMethods.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
    }

    /// <summary>
    /// Wandelt eine Maus-Hook-Nachricht in eine Eingabe um; null für alle nicht ausgewerteten
    /// Nachrichten (die werden normal weitergereicht).
    /// Doppelklick-Nachrichten (WM_*BUTTONDBLCLK) zählen als normales Down: Windows sendet immer
    /// Down → Up → DBLCLK, jeder DBLCLK ist also ein echter neuer Druck → IsRepeat = false
    /// (Maustasten haben keinen Tastatur-Autorepeat, deshalb kein Repeat-Tracking für sie).
    /// Mausrad: genau ein Ereignis pro Raste mit IsDown = true (es gibt kein "Rad loslassen").
    /// </summary>
    private static InputEvent? MapMouseEvent(int msg, in NativeMethods.MSLLHOOKSTRUCT info)
    {
        InputKey key;
        bool isDown = true;

        switch (msg)
        {
            case NativeMethods.WM_LBUTTONDOWN:
            case NativeMethods.WM_LBUTTONDBLCLK:
                key = InputKey.MouseLeft;
                break;
            case NativeMethods.WM_LBUTTONUP:
                key = InputKey.MouseLeft;
                isDown = false;
                break;

            case NativeMethods.WM_RBUTTONDOWN:
            case NativeMethods.WM_RBUTTONDBLCLK:
                key = InputKey.MouseRight;
                break;
            case NativeMethods.WM_RBUTTONUP:
                key = InputKey.MouseRight;
                isDown = false;
                break;

            case NativeMethods.WM_MBUTTONDOWN:
            case NativeMethods.WM_MBUTTONDBLCLK:
                key = InputKey.MouseMiddle;
                break;
            case NativeMethods.WM_MBUTTONUP:
                key = InputKey.MouseMiddle;
                isDown = false;
                break;

            case NativeMethods.WM_XBUTTONDOWN:
            case NativeMethods.WM_XBUTTONUP:
            case NativeMethods.WM_XBUTTONDBLCLK:
                // Im HIWORD von mouseData steht die Button-Kennung (XBUTTON1 / XBUTTON2).
                key = HiWord(info.mouseData) == NativeMethods.XBUTTON1 ? InputKey.MouseX1 : InputKey.MouseX2;
                isDown = msg != NativeMethods.WM_XBUTTONUP;
                break;

            case NativeMethods.WM_MOUSEWHEEL:
                // Vorzeichenbehaftetes HIWORD: > 0 = hoch, sonst runter.
                key = SignedHiWord(info.mouseData) > 0 ? InputKey.WheelUp : InputKey.WheelDown;
                break;

            case NativeMethods.WM_MOUSEHWHEEL:
                key = SignedHiWord(info.mouseData) > 0 ? InputKey.WheelRight : InputKey.WheelLeft;
                break;

            default:
                return null; // Mausbewegung und alle sonstigen Maus-Nachrichten: nicht auswerten
        }

        return new InputEvent(key, isDown, IsRepeat: false, info.pt.X, info.pt.Y);
    }

    // ---------------------------------------------------------------------------
    // Handler-Aufruf
    // ---------------------------------------------------------------------------

    /// <summary>
    /// Ruft den Handler auf. true = Ereignis schlucken. Ausnahmen des Handlers werden gefangen
    /// und ignoriert – sie dürfen NICHT über die native Grenze laufen (Prozess-Aus) und das
    /// Ereignis wird im Fehlerfall nicht geschluckt, sondern normal weitergereicht.
    /// </summary>
    private bool Dispatch(in InputEvent inputEvent)
    {
        var handler = Handler;
        if (handler is null)
            return false;

        try
        {
            return handler(inputEvent);
        }
        catch
        {
            return false;
        }
    }

    // ---------------------------------------------------------------------------
    // Bit-Helfer
    // ---------------------------------------------------------------------------

    /// <summary>HIWORD von mouseData, vorzeichenlos (z. B. XBUTTON1 / XBUTTON2).</summary>
    private static int HiWord(uint value) => (int)((value >> 16) & 0xFFFF);

    /// <summary>HIWORD von mouseData als vorzeichenbehafteter Wheel-Delta-Wert.</summary>
    private static short SignedHiWord(uint value) => unchecked((short)((value >> 16) & 0xFFFF));
}
