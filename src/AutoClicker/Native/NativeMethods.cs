using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace AutoClicker.Native;

/// <summary>
/// Alle Windows-P/Invoke-Deklarationen (user32, kernel32, winmm, dwmapi) sowie
/// Strukturen und Konstanten für den AutoClicker.
/// Ausgelegt auf Windows x64 – z. B. muss <see cref="Marshal.SizeOf{T}"/> für
/// <see cref="INPUT"/> genau 40 Bytes ergeben (wird per Assert geprüft).
/// </summary>
internal static class NativeMethods
{
    /// <summary>
    /// Feste Marke ("ACLK") in <c>dwExtraInfo</c> für alle per SendInput gesendeten
    /// eigenen Eingaben. Die Hooks ignorieren Ereignisse mit dieser Marke vollständig.
    /// </summary>
    public const nuint InjectionMarker = 0x41434C4B;

    /// <summary>Größe einer <see cref="INPUT"/>-Struktur in Bytes (für SendInput cbSize).</summary>
    public static readonly int InputSize = Marshal.SizeOf<INPUT>();

    [ModuleInitializer]
    internal static void EnsureStructSizes()
    {
        Debug.Assert(InputSize == 40, $"INPUT muss auf x64 40 Bytes groß sein (ist {InputSize}).");
        Debug.Assert(Marshal.SizeOf<MSLLHOOKSTRUCT>() == 32, $"MSLLHOOKSTRUCT muss auf x64 32 Bytes groß sein (ist {Marshal.SizeOf<MSLLHOOKSTRUCT>()}).");
        Debug.Assert(Marshal.SizeOf<KBDLLHOOKSTRUCT>() == 24, $"KBDLLHOOKSTRUCT muss auf x64 24 Bytes groß sein (ist {Marshal.SizeOf<KBDLLHOOKSTRUCT>()}).");
    }

    // ---------------------------------------------------------------------------
    // Callback-Delegater
    // ---------------------------------------------------------------------------

    /// <summary>Callback-Typ für Low-Level-Hooks (WH_KEYBOARD_LL / WH_MOUSE_LL).</summary>
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    public delegate IntPtr LowLevelHookProc(int nCode, IntPtr wParam, IntPtr lParam);

    // ---------------------------------------------------------------------------
    // Funktionen
    // ---------------------------------------------------------------------------

    /// <summary>Registriert einen Hook (für Low-Level-Hooks: hMod = GetModuleHandle(null), dwThreadId = 0).</summary>
    [DllImport("user32.dll", SetLastError = true)]
    public static extern IntPtr SetWindowsHookEx(int idHook, LowLevelHookProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern IntPtr GetModuleHandle(string? lpModuleName);

    /// <summary>Nachrichtenschleife des Hook-Threads. Rückgabe: 0 = WM_QUIT, -1 = Fehler, sonst TRUE.</summary>
    [DllImport("user32.dll", SetLastError = true)]
    public static extern int GetMessage(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

    /// <summary>Postet WM_QUIT an die Nachrichtenschleife eines Threads (zum sauberen Beenden).</summary>
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool PostThreadMessage(uint idThread, uint Msg, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll")]
    public static extern uint GetCurrentThreadId();

    /// <summary>Sendet synthetische Eingaben. pInputs ist ein Array aus INPUT-Strukturen.</summary>
    [DllImport("user32.dll", SetLastError = true)]
    public static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    public static extern int GetSystemMetrics(int nIndex);

    [DllImport("user32.dll")]
    public static extern uint MapVirtualKey(uint uCode, uint uMapType);

    /// <summary>
    /// Name einer Taste gemaess aktivem Tastaturlayout. Das lParam ist ein echtes
    /// WM_KEYDOWN-lParam: Scan-Code in Bits 16-23, Extended-Kennzeichnung in Bit 24.
    /// </summary>
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern int GetKeyNameText(int lParam, StringBuilder lpString, int nSize);

    [DllImport("user32.dll")]
    public static extern IntPtr WindowFromPoint(POINT Point);

    [DllImport("user32.dll")]
    public static extern IntPtr GetAncestor(IntPtr hwnd, uint gaFlags);

    /// <summary>Fenster, das gerade Tastatureingaben empfängt (für "kein Klick ins eigene Fenster").</summary>
    [DllImport("user32.dll")]
    public static extern IntPtr GetForegroundWindow();

    /// <summary>Setzt System-Timer-Auflösung auf 1 ms (während des Klickens aktiv).</summary>
    [DllImport("winmm.dll")]
    public static extern uint timeBeginPeriod(uint uPeriod);

    [DllImport("winmm.dll")]
    public static extern uint timeEndPeriod(uint uPeriod);

    /// <summary>Für die dunkle Titelleiste: DWMWA_USE_IMMERSIVE_DARK_MODE.</summary>
    [DllImport("dwmapi.dll")]
    public static extern int DwmSetWindowAttribute(IntPtr hwnd, int dwAttribute, ref int pvAttribute, int cbAttribute);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    // ---------------------------------------------------------------------------
    // Konstanten: Hooks
    // ---------------------------------------------------------------------------

    public const int WH_KEYBOARD_LL = 13;
    public const int WH_MOUSE_LL = 14;

    // ---------------------------------------------------------------------------
    // Konstanten: Fenster-/Nachrichten
    // ---------------------------------------------------------------------------

    public const int WM_QUIT = 0x0012;

    public const int WM_KEYDOWN = 0x0100;
    public const int WM_KEYUP = 0x0101;
    public const int WM_SYSKEYDOWN = 0x0104;
    public const int WM_SYSKEYUP = 0x0105;

    public const int WM_MOUSEMOVE = 0x0200;
    public const int WM_LBUTTONDOWN = 0x0201;
    public const int WM_LBUTTONUP = 0x0202;
    public const int WM_LBUTTONDBLCLK = 0x0203;
    public const int WM_RBUTTONDOWN = 0x0204;
    public const int WM_RBUTTONUP = 0x0205;
    public const int WM_RBUTTONDBLCLK = 0x0206;
    public const int WM_MBUTTONDOWN = 0x0207;
    public const int WM_MBUTTONUP = 0x0208;
    public const int WM_MBUTTONDBLCLK = 0x0209;
    public const int WM_MOUSEWHEEL = 0x020A;
    public const int WM_XBUTTONDOWN = 0x020B;
    public const int WM_XBUTTONUP = 0x020C;
    public const int WM_XBUTTONDBLCLK = 0x020D;
    public const int WM_MOUSEHWHEEL = 0x020E;

    // ---------------------------------------------------------------------------
    // Konstanten: SendInput – Typen
    // ---------------------------------------------------------------------------

    public const uint INPUT_MOUSE = 0;
    public const uint INPUT_KEYBOARD = 1;
    public const uint INPUT_HARDWARE = 2;

    // ---------------------------------------------------------------------------
    // Konstanten: SendInput – Mäuse
    // ---------------------------------------------------------------------------

    public const uint MOUSEEVENTF_MOVE = 0x0001;
    public const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
    public const uint MOUSEEVENTF_LEFTUP = 0x0004;
    public const uint MOUSEEVENTF_RIGHTDOWN = 0x0008;
    public const uint MOUSEEVENTF_RIGHTUP = 0x0010;
    public const uint MOUSEEVENTF_MIDDLEDOWN = 0x0020;
    public const uint MOUSEEVENTF_MIDDLEUP = 0x0040;
    public const uint MOUSEEVENTF_XDOWN = 0x0080;
    public const uint MOUSEEVENTF_XUP = 0x0100;
    public const uint MOUSEEVENTF_WHEEL = 0x0800;
    public const uint MOUSEEVENTF_HWHEEL = 0x1000;
    public const uint MOUSEEVENTF_ABSOLUTE = 0x8000;
    public const uint MOUSEEVENTF_VIRTUALDESK = 0x4000;

    public const int XBUTTON1 = 0x0001; // Maustaste 4 (Zurück)
    public const int XBUTTON2 = 0x0002; // Maustaste 5 (Vor)
    public const int WHEEL_DELTA = 120; // eine Mausrast-Raste

    // ---------------------------------------------------------------------------
    // Konstanten: SendInput – Tastatur
    // ---------------------------------------------------------------------------

    public const uint KEYEVENTF_EXTENDEDKEY = 0x0001;
    public const uint KEYEVENTF_KEYUP = 0x0002;
    public const uint KEYEVENTF_UNICODE = 0x0004;
    public const uint KEYEVENTF_SCANCODE = 0x0008;

    public const uint MAPVK_VK_TO_VSC = 0;
    public const uint MAPVK_VSC_TO_VK = 1;
    public const uint MAPVK_VK_TO_CHAR = 2;
    public const uint MAPVK_VSC_TO_VK_EX = 3;

    // ---------------------------------------------------------------------------
    // Konstanten: Hook-Flags (KBDLLHOOKSTRUCT/MSLLHOOKSTRUCT.flags)
    // ---------------------------------------------------------------------------

    public const uint LLKHF_EXTENDED = 0x01;
    public const uint LLKHF_LOWER_IL_INJECTED = 0x02;
    public const uint LLKHF_INJECTED = 0x10;
    public const uint LLKHF_ALTDOWN = 0x20;
    public const uint LLKHF_UP = 0x80;

    public const uint LLMHF_INJECTED = 0x01;
    public const uint LLMHF_LOWER_IL_INJECTED = 0x02;

    // ---------------------------------------------------------------------------
    // Konstanten: Systemmetriken (GetSystemMetrics)
    // ---------------------------------------------------------------------------

    public const int SM_CXSCREEN = 0;
    public const int SM_CYSCREEN = 1;
    public const int SM_XVIRTUALSCREEN = 76;
    public const int SM_YVIRTUALSCREEN = 77;
    public const int SM_CXVIRTUALSCREEN = 78;
    public const int SM_CYVIRTUALSCREEN = 79;

    // ---------------------------------------------------------------------------
    // Konstanten: Fenster (GetAncestor, ShowWindow)
    // ---------------------------------------------------------------------------

    public const uint GA_PARENT = 1;
    public const uint GA_ROOT = 2;
    public const uint GA_ROOTOWNER = 3;

    public const int SW_HIDE = 0;
    public const int SW_SHOWNORMAL = 1;
    public const int SW_SHOWMINIMIZED = 2;
    public const int SW_SHOWMAXIMIZED = 3;
    public const int SW_MINIMIZE = 6;
    public const int SW_SHOW = 5;
    public const int SW_RESTORE = 9;

    // ---------------------------------------------------------------------------
    // Konstanten: DWM (dunkle Titelleiste)
    // ---------------------------------------------------------------------------

    public const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    public const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;

    // ---------------------------------------------------------------------------
    // Konstanten: Virtuelle Tastencodes (Auswahl)
    // ---------------------------------------------------------------------------

    public const int VK_BACK = 0x08;
    public const int VK_TAB = 0x09;
    public const int VK_CLEAR = 0x0C;
    public const int VK_RETURN = 0x0D;
    public const int VK_SHIFT = 0x10;
    public const int VK_CONTROL = 0x11;
    public const int VK_MENU = 0x12; // Alt
    public const int VK_PAUSE = 0x13;
    public const int VK_CAPITAL = 0x14;
    public const int VK_ESCAPE = 0x1B;
    public const int VK_SPACE = 0x20;
    public const int VK_PRIOR = 0x21; // Bild auf
    public const int VK_NEXT = 0x22; // Bild ab
    public const int VK_END = 0x23;
    public const int VK_HOME = 0x24; // Pos1
    public const int VK_LEFT = 0x25;
    public const int VK_UP = 0x26;
    public const int VK_RIGHT = 0x27;
    public const int VK_DOWN = 0x28;
    public const int VK_PRINT = 0x2A;
    public const int VK_EXECUTE = 0x2B;
    public const int VK_SNAPSHOT = 0x2C; // Druck
    public const int VK_INSERT = 0x2D;
    public const int VK_DELETE = 0x2E;
    public const int VK_HELP = 0x2F;
    public const int VK_LWIN = 0x5B;
    public const int VK_RWIN = 0x5C;
    public const int VK_APPS = 0x5D;
    public const int VK_SLEEP = 0x5F;
    public const int VK_NUMPAD0 = 0x60;
    public const int VK_MULTIPLY = 0x6A;
    public const int VK_ADD = 0x6B;
    public const int VK_SEPARATOR = 0x6C;
    public const int VK_SUBTRACT = 0x6D;
    public const int VK_DECIMAL = 0x6E;
    public const int VK_DIVIDE = 0x6F;
    public const int VK_F1 = 0x70;
    public const int VK_F8 = 0x77;
    public const int VK_NUMLOCK = 0x90;
    public const int VK_SCROLL = 0x91;
    public const int VK_LSHIFT = 0xA0;
    public const int VK_RSHIFT = 0xA1;
    public const int VK_LCONTROL = 0xA2;
    public const int VK_RCONTROL = 0xA3;
    public const int VK_LMENU = 0xA4;
    public const int VK_RMENU = 0xA5;
    public const int VK_BROWSER_BACK = 0xA6;
    public const int VK_BROWSER_FORWARD = 0xA7;
    public const int VK_BROWSER_REFRESH = 0xA8;
    public const int VK_BROWSER_STOP = 0xA9;
    public const int VK_BROWSER_SEARCH = 0xAA;
    public const int VK_BROWSER_FAVORITES = 0xAB;
    public const int VK_BROWSER_HOME = 0xAC;
    public const int VK_VOLUME_MUTE = 0xAD;
    public const int VK_VOLUME_DOWN = 0xAE;
    public const int VK_VOLUME_UP = 0xAF;
    public const int VK_MEDIA_NEXT_TRACK = 0xB0;
    public const int VK_MEDIA_PREV_TRACK = 0xB1;
    public const int VK_MEDIA_STOP = 0xB2;
    public const int VK_MEDIA_PLAY_PAUSE = 0xB3;

    // ---------------------------------------------------------------------------
    // Strukturen
    // ---------------------------------------------------------------------------

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MSG
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public POINT pt;
    }

    /// <summary>Parameter des Tastatur-Hooks (nParam bei WH_KEYBOARD_LL).</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct KBDLLHOOKSTRUCT
    {
        public uint vkCode;
        public uint scanCode;
        public uint flags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    /// <summary>Parameter des Maus-Hooks (nParam bei WH_MOUSE_LL).</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct MSLLHOOKSTRUCT
    {
        public POINT pt;
        public uint mouseData;
        public uint flags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct HARDWAREINPUT
    {
        public uint uMsg;
        public ushort wParamL;
        public ushort wParamH;
    }

    /// <summary>Union der Eingabe-Strukturen (Layout Explicit, wie im Windows-SDK).</summary>
    [StructLayout(LayoutKind.Explicit)]
    public struct INPUTUNION
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
        [FieldOffset(0)] public HARDWAREINPUT hi;
    }

    /// <summary>Eine SendInput-Eingabe. Größe auf x64: 40 Bytes (Typ 4 + Padding 4 + Union 32).</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct INPUT
    {
        public uint type;
        public INPUTUNION U;
    }
}
