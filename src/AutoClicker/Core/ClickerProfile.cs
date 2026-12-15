using AutoClicker.Input;

namespace AutoClicker.Core;

/// <summary>Auslösung: "Halten" (klicken solange Auslöser gedrückt) oder "Umschalten".</summary>
public enum ClickerMode
{
    Hold,
    Toggle,
}

/// <summary>Ein einfacher Klick oder ein Doppelklick pro Intervall.</summary>
public enum ClickType
{
    Single,
    Double,
}

/// <summary>Endlos oder eine feste Anzahl Wiederholungen.</summary>
public enum RepeatMode
{
    Infinite,
    Count,
}

/// <summary>Klicken an der aktuellen Mausposition oder an einer festen Bildschirmkoordinate.</summary>
public enum PositionMode
{
    Current,
    Fixed,
}

/// <summary>
/// Einstellungen eines AutoClicker-Profils. Wird mit System.Text.Json gespeichert
/// (Serialisierung/Dateizugriff folgt in einem späteren Schritt).
/// </summary>
public sealed class ClickerProfile
{
    /// <summary>Anzeigename des Profils (eindeutig innerhalb der Liste).</summary>
    public string Name { get; set; } = "Standard";

    /// <summary>Auslöser-Taste (Standard: Maustaste 4).</summary>
    public InputKey Trigger { get; set; } = InputKey.MouseX1;

    /// <summary>Ziel-Eingabe, die gesendet wird (Standard: Linke Maustaste).</summary>
    public InputKey Target { get; set; } = InputKey.MouseLeft;

    /// <summary>Halten oder Umschalten. Mausrad-Auslöser erzwingt Umschalten.</summary>
    public ClickerMode Mode { get; set; } = ClickerMode.Hold;

    /// <summary>Abstand zwischen Klicks in Millisekunden (intern immer ms, Minimum 1).</summary>
    public double IntervalMs { get; set; } = 100;

    /// <summary>Oberfläche zeigt das Tempo als Klicks/Sekunde statt in ms an.</summary>
    public bool UseCps { get; set; }

    /// <summary>Zufällige Abweichung des Intervalls aktivieren.</summary>
    public bool RandomizeEnabled { get; set; }

    /// <summary>Zufällige Abweichung in Prozent (0–50), gleichverteilt ± um IntervalMs.</summary>
    public int RandomizePercent { get; set; } = 10;

    /// <summary>Einfacher Klick oder Doppelklick pro Intervall.</summary>
    public ClickType ClickType { get; set; } = ClickType.Single;

    /// <summary>Endlos klicken oder nach RepeatCount Klicks aufhören.</summary>
    public RepeatMode RepeatMode { get; set; } = RepeatMode.Infinite;

    /// <summary>Anzahl Klicks, wenn <see cref="RepeatMode"/> = Count ist.</summary>
    public int RepeatCount { get; set; } = 100;

    /// <summary>Aktuelle Mausposition oder feste Koordinate verwenden.</summary>
    public PositionMode PositionMode { get; set; } = PositionMode.Current;

    /// <summary>Feste Klick-X-Koordinate in echten Bildschirm-Pixeln (bei PositionMode.Fixed).</summary>
    public int FixedX { get; set; }

    /// <summary>Feste Klick-Y-Koordinate in echten Bildschirm-Pixeln (bei PositionMode.Fixed).</summary>
    public int FixedY { get; set; }

    /// <summary>
    /// Echte Down/Up-Ereignisse des Auslösers im Hook unterdrücken (nicht an andere
    /// Programme liefern). Verhindert doppelte/hängenbleibende Eingaben, wenn
    /// Auslöser == Ziel ist.
    /// </summary>
    public bool BlockTrigger { get; set; } = true;

    /// <summary>
    /// Unabhängige Kopie des Profils. Alle Werte sind Basistypen oder unveränderliche
    /// <see cref="InputKey"/>-Objekte (die geteilt werden dürfen) – die Kopie ist damit
    /// tief genug und dient der Engine als unveränderlicher Schnappschuss beim Start.
    /// </summary>
    public ClickerProfile Clone() => new()
    {
        Name = Name,
        Trigger = Trigger,
        Target = Target,
        Mode = Mode,
        IntervalMs = IntervalMs,
        UseCps = UseCps,
        RandomizeEnabled = RandomizeEnabled,
        RandomizePercent = RandomizePercent,
        ClickType = ClickType,
        RepeatMode = RepeatMode,
        RepeatCount = RepeatCount,
        PositionMode = PositionMode,
        FixedX = FixedX,
        FixedY = FixedY,
        BlockTrigger = BlockTrigger,
    };
}
