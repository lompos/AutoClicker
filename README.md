# AutoClicker für Windows

Ein schlanker AutoClicker für Windows: Er klickt oder drückt Tasten für dich – im gewünschten Tempo, an der gewünschten Stelle, so oft du willst. Eine einzige EXE-Datei, komplette Oberfläche auf Deutsch, Dark Mode, ein Fenster.

## Herunterladen

Unter **Releases** einfach `AutoClicker.exe` herunterladen und per Doppelklick starten – **keine Installation, kein .NET nötig**.

> **Hinweis:** Windows SmartScreen kann bei unbekannten EXE-Dateien warnen („Der Computer wurde geschützt"). Dann auf **Weitere Informationen → Trotzdem ausführen** klicken.

## Funktionen

- **Frei belegbarer Auslöser:** Start/Stopp per beliebiger Tastatur- oder Maustaste (auch Mausrad oder Zusatztasten wie „Maustaste 4/5")
- **Zwei Modi:** *Halten* (klickt, solange der Auslöser gedrückt ist) oder *Umschalten* (ein Druck startet, der nächste stoppt)
- **Tempo wählbar:** in Millisekunden oder Klicks pro Sekunde, optional mit **Zufallsabweichung** (wirkt natürlicher)
- **Einfach- oder Doppelklick**, **endlos** oder eine **feste Anzahl** Wiederholungen
- **Ziel frei wählbar:** jede Maustaste, das Mausrad oder jede Tastatureingabe; Klicks an der **aktuellen** oder einer **festen Bildschirmposition**
- **Tastatureingaben wiederholen** – als Scan-Code gesendet, funktioniert dadurch in vielen Spielen
- **Profile:** mehrere Einstellungen speichern und jederzeit wechseln
- **Not-Aus-Taste** (Standard: **F8**, änderbar) – stoppt sofort und zuverlässig
- Komplett auf Deutsch, Dark Mode, alles in einem Fenster – keine Registry-Einträge, keine Hintergrunddienste

## Bedienung in 5 Schritten

1. **Auslöser wählen:** Button „Klicken und Taste drücken" anklicken, dann die gewünschte Taste drücken (mit **Esc** abbrechen).
2. **Ziel wählen:** was wiederholt werden soll – z. B. Linke Maustaste, Mausrad oder eine Taste.
3. **Modus wählen:** *Halten* oder *Umschalten*.
4. **Tempo einstellen:** Intervall in ms oder Klicks/Sekunde, optional Zufallsabweichung; bei Bedarf Anzahl und Position festlegen.
5. **Großen Schalter „AN" klicken** – fertig. Ab jetzt reagiert der Auslöser.

**Not-Aus:** Drücke jederzeit **F8** – das stoppt alles sofort und stellt den Schalter auf AUS.

## Tipps

- **Auslöser = Ziel ist erlaubt und nützlich:** z. B. „Linke Maustaste halten" → solange Linksklicks automatisch gestreut werden. Auch „Taste E halten" → E wird wiederholt.
- **Mausrad hat kein „Halten":** Wenn das Mausrad als Auslöser belegt ist, schaltet die App automatisch auf *Umschalten* um.
- **Die App bleibt immer bedienbar:** Über dem eigenen Fenster wird nie geklickt – du kommst also immer an die Schalter und Einstellungen heran.
- Der Auslöser wird standardmäßig **abgefangen** und erreicht das andere Programm nicht – so löst z. B. ein gehaltenes „E" nicht doppelt aus. Das kannst du pro Profil auch abschalten.

## Wo liegen die Einstellungen?

Alles wird in einer einzigen JSON-Datei gespeichert:

- Einstellungen und Profile: `%APPDATA%\AutoClicker\settings.json`
- Fehlerlog (falls etwas schiefläuft): `%APPDATA%\AutoClicker\error.log`

## Grenzen und Hinweise

- **Administrator-Programme:** Fenster von Programmen, die als Administrator laufen, können ohne Administratorrechte nicht bedient werden (Windows-Schutzmechanismus UIPI). Dann den AutoClicker ebenfalls per Rechtsklick → *Als Administrator ausführen* starten.
- **Spiele/Anti-Cheat:** Manche Spiele und Anti-Cheat-Systeme verbieten Autoklicker – deren Nutzung kann zum Ausschluss führen. Nutzung auf eigene Verantwortung.
- Es läuft nur **eine Instanz** gleichzeitig – ein zweiter Start holt das vorhandene Fenster nach vorne.

## Selbst bauen

Voraussetzung: [.NET 9 SDK](https://dotnet.microsoft.com/download/dotnet/9.0)

```powershell
dotnet build            # kompilieren und testen
./publish.ps1           # fertige Einzel-EXE erzeugen
```

Ergebnis: `publish/AutoClicker.exe` – single file, self-contained (win-x64), läuft ohne installiertes .NET.

## Projektstruktur

| Pfad | Zweck |
|---|---|
| `src/AutoClicker/Core/` | Klick-Engine, Profile, Einstellungen, Steuerungslogik, Speichern/Laden |
| `src/AutoClicker/Input/` | Tasten-Modell, Low-Level-Hooks (Eingaben lesen), SendInput (Eingaben senden) |
| `src/AutoClicker/Native/` | Alle Windows-API-Aufrufe (P/Invoke) |
| `src/AutoClicker/Themes/` | Farben und Styles (Dark Mode) |
| `src/AutoClicker/Views/` | Dialoge (z. B. Profil umbenennen) |
| `tools/` | kleine Hilfsprogramme für das Projekt |
| `publish.ps1` | Skript: erzeugt `publish/AutoClicker.exe` |
| `AutoClicker.sln` | Projektmappe (für Visual Studio / `dotnet`) |
| `README.md` | diese Datei |
