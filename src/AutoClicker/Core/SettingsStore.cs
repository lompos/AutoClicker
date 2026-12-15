using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using AutoClicker.Input;

namespace AutoClicker.Core;

/// <summary>
/// Zuständig für das Laden und Speichern der Einstellungen als JSON unter
/// %APPDATA%\AutoClicker\settings.json.
///
/// Eigene JsonConverter sind nicht nötig: <see cref="InputKey"/> ist ein positionaler
/// <c>record</c>, dessen berechnete Properties (<c>IsWheel</c>, <c>IsMouseButton</c>,
/// <c>DisplayName</c>) mit <see cref="JsonIgnoreAttribute"/> markiert sind. System.Text.Json
/// schreibt dadurch genau <c>Kind</c> und <c>VirtualKey</c> und rekonstruiert das Objekt beim
/// Lesen über den positionierten Konstruktor – identisch hin- und zurückgespeichert.
/// Unbekannte JSON-Felder ignoriert System.Text.Json standardmäßig, alte Dateien stören
/// also nicht, wenn das Datenmodell später wächst.
/// </summary>
public static class SettingsStore
{
    /// <summary>Vollständiger Pfad der Einstellungsdatei: %APPDATA%\AutoClicker\settings.json.</summary>
    public static string FilePath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "AutoClicker",
        "settings.json");

    /// <summary>
    /// JSON-Optionen: schön formatiert, Enums (ClickerMode, ClickType, ... und InputKeyKind)
    /// als Klartext-Namen statt Zahlen, Property-Namen beim Lesen case-insensitiv.
    /// </summary>
    private static readonly JsonSerializerOptions JsonOptions = CreateJsonOptions();

    /// <summary>Erzeugt die JSON-Optionen (oben beschrieben); getrennt, weil Converters erst nach dem Initializer ergänzbar sind.</summary>
    private static JsonSerializerOptions CreateJsonOptions()
    {
        var options = new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNameCaseInsensitive = true,
        };
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }

    /// <summary>
    /// Lädt die Einstellungen und repariert sie mit <see cref="Normalize"/>. Wirft garantiert
    /// nie: fehlt die Datei, gibt es Standardwerte; ist das JSON kaputt (oder enthält nur
    /// „null“), wird die Datei als settings.broken-&lt;yyyyMMdd-HHmmss&gt;.json gesichert und
    /// es gibt ebenfalls Standardwerte.
    /// </summary>
    public static AppSettings Load()
    {
        try
        {
            if (!File.Exists(FilePath))
                return Normalize(new AppSettings());

            try
            {
                string json = File.ReadAllText(FilePath);
                AppSettings? settings = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
                if (settings is not null)
                    return Normalize(settings);
                // Gültiges JSON, das als Ganzes „null“ ist → wie eine kaputte Datei behandeln.
            }
            catch (JsonException)
            {
                // Kaputtes/unvollständiges JSON → wie eine kaputte Datei behandeln.
            }

            MoveBrokenFileAside();
            return Normalize(new AppSettings());
        }
        catch
        {
            // Alle übrigen Fehler (fehlender Ordner, Zugriffsverbot, IO, ...) ebenfalls fangen:
            // Load() darf die App beim Start niemals abstürzen lassen → Standardwerte.
            return Normalize(new AppSettings());
        }
    }

    /// <summary>
    /// Speichert die Einstellungen atomar: erst vollständig nach settings.json.tmp schreiben,
    /// dann über die echte Datei bewegen – so bleibt settings.json auch bei einem Fehler
    /// (Platte voll, Strom weg) gültig. IO-Fehler werden bewusst NICHT gefangen; die
    /// Oberfläche fängt sie und zeigt dem Nutzer einen Hinweis.
    /// </summary>
    public static void Save(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        string directory = Path.GetDirectoryName(FilePath)!;
        Directory.CreateDirectory(directory);

        string tempPath = Path.Combine(directory, "settings.json.tmp");
        try
        {
            File.WriteAllText(tempPath, JsonSerializer.Serialize(settings, JsonOptions));
            File.Move(tempPath, FilePath, overwrite: true);
        }
        catch
        {
            // Temporäre Datei aufräumen, den eigentlichen Fehler aber weiterreichen.
            try { File.Delete(tempPath); } catch { }
            throw;
        }
    }

    /// <summary>
    /// Repariert die Einstellungen IN PLACE und gibt sie zurück: leere Profilliste, leere oder
    /// doppelte Profilnamen, ungültige Zahlenwerte und null-Eingaben (JSON kann null auch in
    /// nicht-nullable Properties schreiben) werden auf sinnvolle Werte gesetzt bzw. eingeklemmt.
    /// </summary>
    public static AppSettings Normalize(AppSettings s)
    {
        // --- Profile: mindestens eines, Namen eindeutig ---
        if (s.Profiles is null || s.Profiles.Count == 0)
            s.Profiles = [new ClickerProfile { Name = AppSettings.DefaultProfileName }];

        // Duplikate prüfen wir case-insensitiv – für Nutzer sind "Test" und "test" dasselbe.
        var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int nextFreeNumber = 2; // erzeugt "Profil 2", "Profil 3", ...
        foreach (ClickerProfile profile in s.Profiles)
        {
            profile.Name = profile.Name?.Trim() ?? string.Empty;
            if (profile.Name.Length == 0 || !usedNames.Add(profile.Name))
            {
                string candidate;
                do
                {
                    candidate = $"Profil {nextFreeNumber++}";
                }
                while (!usedNames.Add(candidate));
                profile.Name = candidate;
            }
        }

        // --- Not-Aus-Taste ---
        s.EmergencyStopKey ??= InputKey.DefaultEmergencyStop;

        // --- Werte je Profil ---
        foreach (ClickerProfile profile in s.Profiles)
        {
            profile.Trigger ??= InputKey.MouseX1;
            profile.Target ??= InputKey.MouseLeft;

            if (double.IsNaN(profile.IntervalMs) || double.IsInfinity(profile.IntervalMs))
                profile.IntervalMs = 100;
            else
                profile.IntervalMs = Math.Clamp(profile.IntervalMs, 1, 3_600_000);

            profile.RandomizePercent = Math.Clamp(profile.RandomizePercent, 0, 50);
            profile.RepeatCount = Math.Clamp(profile.RepeatCount, 1, 1_000_000);

            // Wäre der Auslöser die Not-Aus-Taste, könnte man den Not-Aus nicht mehr vom
            // Auslöser unterscheiden und die App wäre evtl. nicht mehr erreichbar.
            if (profile.Trigger == s.EmergencyStopKey)
                profile.Trigger = InputKey.MouseX1;
        }

        // --- Aktives Profil muss existieren, sonst erstes Profil aktivieren ---
        if (!s.Profiles.Any(p => string.Equals(p.Name, s.ActiveProfileName, StringComparison.OrdinalIgnoreCase)))
            s.ActiveProfileName = s.Profiles[0].Name;

        return s;
    }

    /// <summary>
    /// Benennt eine kaputte Datei in settings.broken-&lt;yyyyMMdd-HHmmss&gt;.json um (gleicher
    /// Ordner), damit der Nutzer sie notfalls anschauen kann. Jeder Fehler beim Umbenennen
    /// wird komplett geschluckt – die Standardwerte gibt es auch so.
    /// </summary>
    private static void MoveBrokenFileAside()
    {
        try
        {
            string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            string brokenPath = Path.Combine(Path.GetDirectoryName(FilePath)!, $"settings.broken-{stamp}.json");
            File.Move(FilePath, brokenPath, overwrite: true);
        }
        catch
        {
            // Bewusst leer: Umbenennen ist nur ein Service, kein Muss.
        }
    }
}
