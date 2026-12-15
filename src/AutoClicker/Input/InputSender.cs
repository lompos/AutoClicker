using AutoClicker.Native;

namespace AutoClicker.Input;

/// <summary>
/// Sendet alle eigenen Eingaben per SendInput. Jedes Ereignis erhält
/// <see cref="NativeMethods.InjectionMarker"/> in <c>dwExtraInfo</c>, damit die
/// eigenen Hooks (<see cref="InputHook"/>) diese Ereignisse erkennen und statt
/// sie auszuwerten einfach ungehindert durchlassen.
/// </summary>
public static class InputSender
{
    /// <summary>
    /// Drückt eine Taste bzw. Maustaste; das zugehörige Loslassen sendet
    /// <see cref="Release"/>.
    /// Mausrad-Keys tun hier nichts: eine Mausrad-Raste ist ein Einzelereignis ohne
    /// gedrückten Zustand (ein Rad kann man nicht "halten") – dafür gibt es
    /// <see cref="WheelNotch"/>.
    /// </summary>
    public static void Press(InputKey key)
    {
        switch (key.Kind)
        {
            case InputKeyKind.Keyboard:
                SendKey(key.VirtualKey, keyUp: false);
                break;
            case InputKeyKind.MouseLeft:
                SendMouse(NativeMethods.MOUSEEVENTF_LEFTDOWN);
                break;
            case InputKeyKind.MouseRight:
                SendMouse(NativeMethods.MOUSEEVENTF_RIGHTDOWN);
                break;
            case InputKeyKind.MouseMiddle:
                SendMouse(NativeMethods.MOUSEEVENTF_MIDDLEDOWN);
                break;
            case InputKeyKind.MouseX1:
                SendMouse(NativeMethods.MOUSEEVENTF_XDOWN, NativeMethods.XBUTTON1);
                break;
            case InputKeyKind.MouseX2:
                SendMouse(NativeMethods.MOUSEEVENTF_XDOWN, NativeMethods.XBUTTON2);
                break;
            // WheelUp/WheelDown/WheelLeft/WheelRight: bewusst nichts zu tun (siehe Doku).
        }
    }

    /// <summary>
    /// Lässt eine Taste bzw. Maustaste los (Paar zu <see cref="Press"/>).
    /// Mausrad-Keys tun hier nichts – Rasten haben keinen Loslass-Zustand.
    /// </summary>
    public static void Release(InputKey key)
    {
        switch (key.Kind)
        {
            case InputKeyKind.Keyboard:
                SendKey(key.VirtualKey, keyUp: true);
                break;
            case InputKeyKind.MouseLeft:
                SendMouse(NativeMethods.MOUSEEVENTF_LEFTUP);
                break;
            case InputKeyKind.MouseRight:
                SendMouse(NativeMethods.MOUSEEVENTF_RIGHTUP);
                break;
            case InputKeyKind.MouseMiddle:
                SendMouse(NativeMethods.MOUSEEVENTF_MIDDLEUP);
                break;
            case InputKeyKind.MouseX1:
                SendMouse(NativeMethods.MOUSEEVENTF_XUP, NativeMethods.XBUTTON1);
                break;
            case InputKeyKind.MouseX2:
                SendMouse(NativeMethods.MOUSEEVENTF_XUP, NativeMethods.XBUTTON2);
                break;
            // WheelUp/WheelDown/WheelLeft/WheelRight: bewusst nichts zu tun (siehe Doku).
        }
    }

    /// <summary>
    /// Sendet genau eine Mausrad-Raste in Richtung des Mausrad-Keys:
    /// hoch/rechts positiv (+<see cref="NativeMethods.WHEEL_DELTA"/>),
    /// runter/links negativ. Waagerechtes Scrollen nutzt
    /// <see cref="NativeMethods.MOUSEEVENTF_HWHEEL"/>. Andere Keys tun nichts.
    /// </summary>
    public static void WheelNotch(InputKey key)
    {
        switch (key.Kind)
        {
            case InputKeyKind.WheelUp:
                SendMouse(NativeMethods.MOUSEEVENTF_WHEEL, unchecked((uint)NativeMethods.WHEEL_DELTA));
                break;
            case InputKeyKind.WheelDown:
                SendMouse(NativeMethods.MOUSEEVENTF_WHEEL, unchecked((uint)(-NativeMethods.WHEEL_DELTA)));
                break;
            case InputKeyKind.WheelRight:
                SendMouse(NativeMethods.MOUSEEVENTF_HWHEEL, unchecked((uint)NativeMethods.WHEEL_DELTA));
                break;
            case InputKeyKind.WheelLeft:
                SendMouse(NativeMethods.MOUSEEVENTF_HWHEEL, unchecked((uint)(-NativeMethods.WHEEL_DELTA)));
                break;
        }
    }

    /// <summary>
    /// Bewegt den Mauszeiger auf eine absolute Pixelposition im virtuellen Desktop
    /// (alle Monitore). SendInput will bei <c>MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK</c>
    /// normierte Koordinaten 0–65535; die Umrechnung erfolgt über die Ausdehnung
    /// des virtuellen Desktops.
    /// </summary>
    public static void MoveTo(int x, int y)
    {
        int vx = NativeMethods.GetSystemMetrics(NativeMethods.SM_XVIRTUALSCREEN);
        int vy = NativeMethods.GetSystemMetrics(NativeMethods.SM_YVIRTUALSCREEN);
        int vw = NativeMethods.GetSystemMetrics(NativeMethods.SM_CXVIRTUALSCREEN);
        int vh = NativeMethods.GetSystemMetrics(NativeMethods.SM_CYVIRTUALSCREEN);

        // Ganzzahlrechnung; Werte außerhalb des Desktops laufen bei Windows mit.
        int nx = ((x - vx) * 65535) / (vw - 1);
        int ny = ((y - vy) * 65535) / (vh - 1);

        Send(MouseInput(nx, ny, mouseData: 0,
            NativeMethods.MOUSEEVENTF_MOVE | NativeMethods.MOUSEEVENTF_ABSOLUTE | NativeMethods.MOUSEEVENTF_VIRTUALDESK));
    }

    /// <summary>
    /// Aktuelle Mauszeiger-Position in echten Bildschirm-Pixeln. Schlägt
    /// <see cref="NativeMethods.GetCursorPos"/> fehl (z. B. gesperrter Desktop),
    /// wird der zuletzt bekannte Wert geliefert (Anfang: 0,0) – diese Methode wirft nie.
    /// </summary>
    public static (int X, int Y) GetCursor()
    {
        if (NativeMethods.GetCursorPos(out NativeMethods.POINT p))
        {
            _lastCursor = (p.X, p.Y);
        }

        return _lastCursor;
    }

    /// <summary>Zuletzt erfolgreiche Cursor-Position als Fallback bei Fehlern.</summary>
    private static (int X, int Y) _lastCursor;

    // ---------------------------------------------------------------------------
    // Helper
    // ---------------------------------------------------------------------------

    /// <summary>
    /// Tastatur-Ereignis im Scan-Code-Modus (<c>wVk = 0</c>, Scan-Code per
    /// <see cref="NativeMethods.MapVirtualKey"/>, <c>KEYEVENTF_SCANCODE</c>):
    /// funktioniert auch in Spielen, die virtuelle Codes ignorieren.
    /// </summary>
    private static void SendKey(int virtualKey, bool keyUp)
    {
        ushort scan = (ushort)(NativeMethods.MapVirtualKey((uint)virtualKey, NativeMethods.MAPVK_VK_TO_VSC) & 0xFF);

        uint flags = NativeMethods.KEYEVENTF_SCANCODE;
        if (InputKey.IsExtendedKey(virtualKey))
        {
            flags |= NativeMethods.KEYEVENTF_EXTENDEDKEY;
        }

        if (keyUp)
        {
            flags |= NativeMethods.KEYEVENTF_KEYUP;
        }

        Send(KeyInput(scan, flags));
    }

    /// <summary>Sendet ein Maus-Ereignis ohne Positionsänderung (dx = dy = 0).</summary>
    private static void SendMouse(uint flags, uint mouseData = 0)
        => Send(MouseInput(0, 0, mouseData, flags));

    private static NativeMethods.INPUT MouseInput(int dx, int dy, uint mouseData, uint flags) => new()
    {
        type = NativeMethods.INPUT_MOUSE,
        U = new NativeMethods.INPUTUNION
        {
            mi = new NativeMethods.MOUSEINPUT
            {
                dx = dx,
                dy = dy,
                mouseData = mouseData,
                dwFlags = flags,
                time = 0,
                dwExtraInfo = (IntPtr)NativeMethods.InjectionMarker,
            },
        },
    };

    private static NativeMethods.INPUT KeyInput(ushort scan, uint flags) => new()
    {
        type = NativeMethods.INPUT_KEYBOARD,
        U = new NativeMethods.INPUTUNION
        {
            ki = new NativeMethods.KEYBDINPUT
            {
                wVk = 0,
                wScan = scan,
                dwFlags = flags,
                time = 0,
                dwExtraInfo = (IntPtr)NativeMethods.InjectionMarker,
            },
        },
    };

    /// <summary>
    /// Schickt genau ein Ereignis und meldet, ob SendInput die erwartete Anzahl
    /// (1) injiziert hat. Ein Zu-wenig (z. B. gesperrter Desktop oder UIPI-Block)
    /// wird bewusst ignoriert – hier wird nie geworfen.
    /// </summary>
    private static bool Send(NativeMethods.INPUT input)
        => NativeMethods.SendInput(1, [input], NativeMethods.InputSize) == 1;
}
