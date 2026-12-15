using AutoClicker.Input;
using AutoClicker.Native;

namespace AutoClicker.Core;

/// <summary>
/// Globale Einstellungen inklusive aller Profile. Wird mit System.Text.Json nach
/// %APPDATA%\AutoClicker\settings.json geschrieben (Laden/Speichern folgt in einem
/// späteren Schritt).
/// </summary>
public sealed class AppSettings
{
    /// <summary>Name des automatisch vorhandenen Standardprofils.</summary>
    public const string DefaultProfileName = "Standard";

    /// <summary>Alle Profile, mindestens eines ("Standard").</summary>
    public List<ClickerProfile> Profiles { get; set; } = [new ClickerProfile { Name = DefaultProfileName }];

    /// <summary>Name des aktuell aktiven Profils.</summary>
    public string ActiveProfileName { get; set; } = DefaultProfileName;

    /// <summary>Not-Aus-Taste (Standard: F8). Stoppt sofort jedes Klicken und wird immer geschluckt.</summary>
    public InputKey EmergencyStopKey { get; set; } = InputKey.Keyboard(NativeMethods.VK_F8);

    /// <summary>Letzte Fensterposition (waagerecht, geräteunabhängige Pixel), falls gespeichert.</summary>
    public double? WindowLeft { get; set; }

    /// <summary>Letzte Fensterposition (senkrecht, geräteunabhängige Pixel), falls gespeichert.</summary>
    public double? WindowTop { get; set; }

    /// <summary>Fenster immer im Vordergrund.</summary>
    public bool AlwaysOnTop { get; set; }
}
