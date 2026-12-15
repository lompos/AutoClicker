using System.Text;
using System.Text.Json.Serialization;
using AutoClicker.Native;

namespace AutoClicker.Input;

/// <summary>Art einer Eingabe: Tastatur, Maustaste oder Mausrad-Richtung.</summary>
public enum InputKeyKind
{
    Keyboard,
    MouseLeft,
    MouseRight,
    MouseMiddle,
    MouseX1,
    MouseX2,
    WheelUp,
    WheelDown,
    WheelLeft,
    WheelRight,
}

/// <summary>
/// Eine unveränderliche Eingabe (Tastaturtaste, Maustaste oder Mausrad-Schritt).
/// Gleichheit bestimmt sich allein aus <see cref="Kind"/> + <see cref="VirtualKey"/>.
/// lässt sich mit System.Text.Json speichern (nur Kind + VirtualKey serialisiert).
/// </summary>
public sealed record InputKey(InputKeyKind Kind, int VirtualKey)
{
    /// <summary>Mausrad-Eingaben (kein "Halten" möglich → erzwingt Umschalten-Modus).</summary>
    [JsonIgnore]
    public bool IsWheel => Kind is InputKeyKind.WheelUp or InputKeyKind.WheelDown
        or InputKeyKind.WheelLeft or InputKeyKind.WheelRight;

    /// <summary>Echte Maustaste (links, rechts, mittel, X1, X2).</summary>
    [JsonIgnore]
    public bool IsMouseButton => Kind is InputKeyKind.MouseLeft or InputKeyKind.MouseRight
        or InputKeyKind.MouseMiddle or InputKeyKind.MouseX1 or InputKeyKind.MouseX2;

    /// <summary>Deutscher Anzeigename, z. B. "Linke Maustaste", "F8", "Leertaste".</summary>
    [JsonIgnore]
    public string DisplayName => Kind switch
    {
        InputKeyKind.Keyboard => KeyboardDisplayName(VirtualKey),
        InputKeyKind.MouseLeft => "Linke Maustaste",
        InputKeyKind.MouseRight => "Rechte Maustaste",
        InputKeyKind.MouseMiddle => "Mittlere Maustaste",
        InputKeyKind.MouseX1 => "Maustaste 4 (Zurück)",
        InputKeyKind.MouseX2 => "Maustaste 5 (Vor)",
        InputKeyKind.WheelUp => "Mausrad hoch",
        InputKeyKind.WheelDown => "Mausrad runter",
        InputKeyKind.WheelLeft => "Mausrad links",
        InputKeyKind.WheelRight => "Mausrad rechts",
        _ => "Unbekannt",
    };

    // ---------------------------------------------------------------------------
    // Fabrikmethoden
    // ---------------------------------------------------------------------------

    /// <summary>Tastaturtaste mit virtuellem Tastencode (VK-Code), z. B. <c>InputKey.Keyboard(0x77)</c> für F8.</summary>
    public static InputKey Keyboard(int virtualKey) => new(InputKeyKind.Keyboard, virtualKey);

    public static InputKey MouseLeft { get; } = new(InputKeyKind.MouseLeft, 0);
    public static InputKey MouseRight { get; } = new(InputKeyKind.MouseRight, 0);
    public static InputKey MouseMiddle { get; } = new(InputKeyKind.MouseMiddle, 0);
    public static InputKey MouseX1 { get; } = new(InputKeyKind.MouseX1, 0);
    public static InputKey MouseX2 { get; } = new(InputKeyKind.MouseX2, 0);
    public static InputKey WheelUp { get; } = new(InputKeyKind.WheelUp, 0);
    public static InputKey WheelDown { get; } = new(InputKeyKind.WheelDown, 0);
    public static InputKey WheelLeft { get; } = new(InputKeyKind.WheelLeft, 0);
    public static InputKey WheelRight { get; } = new(InputKeyKind.WheelRight, 0);

    /// <summary>Not-Aus-Taste des Standardprofils (F8).</summary>
    public static InputKey DefaultEmergencyStop { get; } = Keyboard(NativeMethods.VK_F8);

    // ---------------------------------------------------------------------------
    // Tastaturanamen
    // ---------------------------------------------------------------------------

    /// <summary>
    /// Deutscher Name der Taste: zuerst die eigene Tabelle (garantiert die deutschen
    /// Namen wie "Leertaste", "Strg links", "Num 5" – GetKeyNameText liefert dafür
    /// ROHKAPITAL-Namen wie "LEER", "STRG", "5 (ZEHNERTASTATUR)"); für unbekannte
    /// Tasten (z. B. OEM-Tasten wie "ß", "#") wird Windows per
    /// <see cref="NativeMethods.GetKeyNameText"/> gefragt; zuletzt "Taste 0x..".
    /// </summary>
    private static string KeyboardDisplayName(int vk)
    {
        if (FallbackNames.TryGetValue((uint)vk, out string? germanName))
        {
            return germanName;
        }

        // GetKeyNameText erwartet ein echtes WM_KEYDOWN-lParam: Scan-Code in
        // Bits 16-23, Extended-Kennzeichnung in Bit 24. (Reine Scan-Codes in
        // Bits 0-15, wie in der Doku beschrieben, liefern in der Praxis leer zurück.)
        uint scan = NativeMethods.MapVirtualKey((uint)vk, NativeMethods.MAPVK_VK_TO_VSC) & 0xFF;
        int lParam = unchecked((int)((scan << 16) | (IsExtendedKey(vk) ? 0x0100_0000u : 0u)));
        var sb = new StringBuilder(128);
        int len = NativeMethods.GetKeyNameText(lParam, sb, sb.Capacity);
        string? name = len > 0 ? sb.ToString().Trim() : null;

        return name ?? $"Taste 0x{vk:X2}";
    }

    /// <summary>
    /// True, wenn die Taste das Extended-Bit trägt (für KEYEVENTF_EXTENDEDKEY und
    /// Extended-Markierung im Hook). Orientierung: Microsoft-Doku zu Extended Keys.
    /// </summary>
    public static bool IsExtendedKey(int vk) => vk switch
    {
        NativeMethods.VK_SHIFT or NativeMethods.VK_CONTROL or NativeMethods.VK_MENU => false,
        NativeMethods.VK_PRIOR or NativeMethods.VK_NEXT or NativeMethods.VK_END or NativeMethods.VK_HOME => true,
        NativeMethods.VK_LEFT or NativeMethods.VK_UP or NativeMethods.VK_RIGHT or NativeMethods.VK_DOWN => true,
        NativeMethods.VK_SNAPSHOT or NativeMethods.VK_INSERT or NativeMethods.VK_DELETE => true,
        NativeMethods.VK_LWIN or NativeMethods.VK_RWIN or NativeMethods.VK_APPS => true,
        NativeMethods.VK_DIVIDE or NativeMethods.VK_NUMLOCK => true,
        NativeMethods.VK_RCONTROL or NativeMethods.VK_RMENU => true,
        NativeMethods.VK_SLEEP => true,
        >= 0xA6 and <= 0xB3 => true, // Browser-, Lautstärke- und Medientasten
        _ => false,
    };

    private static readonly Dictionary<uint, string> FallbackNames = CreateFallbackNames();

    private static Dictionary<uint, string> CreateFallbackNames()
    {
        var d = new Dictionary<uint, string>
        {
            [0x08] = "Rücktaste",
            [0x09] = "Tab",
            [0x0C] = "Clear",
            [0x0D] = "Enter",
            [0x10] = "Umschalt",
            [0x11] = "Strg",
            [0x12] = "Alt",
            [0x13] = "Pause",
            [0x14] = "Feststelltaste",
            [0x1B] = "Esc",
            [0x20] = "Leertaste",
            [0x21] = "Bild auf",
            [0x22] = "Bild ab",
            [0x23] = "Ende",
            [0x24] = "Pos1",
            [0x25] = "Pfeil links",
            [0x26] = "Pfeil oben",
            [0x27] = "Pfeil rechts",
            [0x28] = "Pfeil unten",
            [0x2C] = "Druck",
            [0x2D] = "Einfügen",
            [0x2E] = "Entfernen",
            [0x2F] = "Hilfe",
            [0x5B] = "Windows links",
            [0x5C] = "Windows rechts",
            [0x5D] = "Anwendungstaste",
            [0x5F] = "Ruhen",
            [0x6A] = "Num *",
            [0x6B] = "Num +",
            [0x6C] = "Num ,",
            [0x6D] = "Num -",
            [0x6E] = "Num .",
            [0x6F] = "Num /",
            [0x90] = "Num-Taste",
            [0x91] = "Rollen",
            [0xA0] = "Umschalt links",
            [0xA1] = "Umschalt rechts",
            [0xA2] = "Strg links",
            [0xA3] = "Strg rechts",
            [0xA4] = "Alt links",
            [0xA5] = "Alt rechts",
            [0xA6] = "Browser zurück",
            [0xA7] = "Browser vor",
            [0xA8] = "Browser aktualisieren",
            [0xA9] = "Browser beenden",
            [0xAA] = "Browser suchen",
            [0xAB] = "Browser Favoriten",
            [0xAC] = "Browser Start",
            [0xAD] = "Stummschalten",
            [0xAE] = "Leiser",
            [0xAF] = "Lauter",
            [0xB0] = "Nächster Titel",
            [0xB1] = "Vorheriger Titel",
            [0xB2] = "Wiedergabe Stopp",
            [0xB3] = "Wiedergabe/Pause",
        };

        for (uint c = 0x30; c <= 0x39; c++) d[c] = ((char)c).ToString(); // 0–9
        for (uint c = 0x41; c <= 0x5A; c++) d[c] = ((char)c).ToString(); // A–Z
        for (int i = 0; i < 10; i++) d[(uint)(0x60 + i)] = $"Num {i}"; // Ziffernblock
        for (int i = 0; i < 24; i++) d[(uint)(0x70 + i)] = $"F{i + 1}"; // F1–F24

        return d;
    }
}
