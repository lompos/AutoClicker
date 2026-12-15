using System;
using System.Windows;
using System.Windows.Interop;

namespace AutoClicker.Native;

/// <summary>
/// Kleiner Helfer für das Windows-Design eines Fensters (DWM), z. B. die dunkle Titelleiste.
/// </summary>
public static class WindowTheme
{
    /// <summary>
    /// DWMWA_USE_IMMERSIVE_DARK_MODE bei älteren Windows-10-Builds (vor 2004 hieß das
    /// Attribut noch 19). NativeMethods kennt nur den offiziellen Wert 20.
    /// </summary>
    private const int DwmwaUseImmersiveDarkModeLegacy = 19;

    /// <summary>
    /// Aktiviert die dunkle Titelleiste für das angegebene Fenster über
    /// <c>DwmSetWindowAttribute(DWMWA_USE_IMMERSIVE_DARK_MODE = 20)</c>.
    /// Bei älteren Windows-10-Versionen wird als Fallback Attribut 19 versucht.
    /// Die Methode wirft niemals – ist die dunkle Titelleiste nicht verfügbar,
    /// bleibt das Fenster einfach, wie es ist (reine Kosmetik).
    /// </summary>
    public static void ApplyDarkTitleBar(Window window)
    {
        try
        {
            var helper = new WindowInteropHelper(window);

            // Das HWND existiert erst nach dem ersten Show – bei Bedarf erzeugen lassen.
            var hwnd = helper.Handle;
            if (hwnd == IntPtr.Zero)
            {
                helper.EnsureHandle();
                hwnd = helper.Handle;
            }

            if (hwnd == IntPtr.Zero)
            {
                return;
            }

            int on = 1;
            var result = NativeMethods.DwmSetWindowAttribute(
                hwnd, NativeMethods.DWMWA_USE_IMMERSIVE_DARK_MODE, ref on, sizeof(int));

            if (result != 0)
            {
                // Älteres Windows 10: Attribut 20 nicht gekannt – mit dem Legacy-Wert 19 versuchen.
                NativeMethods.DwmSetWindowAttribute(
                    hwnd, DwmwaUseImmersiveDarkModeLegacy, ref on, sizeof(int));
            }
        }
        catch
        {
            // Absichtlich leer: Fehler bei der Titelleiste werden ignoriert.
        }
    }
}
