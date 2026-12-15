namespace AutoClicker.Input;

/// <summary>
/// Eine von <see cref="InputHook"/> gemeldete Eingabe. Wird synchron im Hook-Callback
/// erzeugt und an den Handler weitergereicht.
/// </summary>
/// <param name="Key">Die Taste (Tastatur, Maustaste oder Mausrad-Richtung).</param>
/// <param name="IsDown">
/// true = gedrückt, false = losgelassen. Mausrad-Eingaben haben kein Loslassen:
/// pro Raste kommt genau EIN Ereignis mit IsDown = true.
/// </param>
/// <param name="IsRepeat">
/// true bei Tastatur-Autorepeat (KeyDown wiederholt sich, ohne dass KeyUp dazwischen war).
/// Bei Maustasten, Doppelklick-Meldungen und Mausrad immer false.
/// </param>
/// <param name="X">
/// X-Bildschirmkoordinate in Pixeln: bei Mausereignissen aus der Hook-Nachricht,
/// bei Tastaturereignissen die Cursorposition zum Zeitpunkt des Ereignisses.
/// </param>
/// <param name="Y">Y-Bildschirmkoordinate, wie <paramref name="X"/>.</param>
public readonly record struct InputEvent(InputKey Key, bool IsDown, bool IsRepeat, int X, int Y);
