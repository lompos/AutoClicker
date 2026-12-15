# AutoClicker

AutoClicker für Windows: klickt oder drückt in einstellbaren Intervallen – auslösbar per
Maustaste, Tastatur oder Mausrad. Moderne Oberfläche auf Deutsch, Dark Mode, alles in einem
einzigen Fenster. Ergebnis ist eine einzelne EXE (self-contained, win-x64).

## Funktionen

- Auslöser frei belegbar: Maustasten (inkl. Maustaste 4/5), Tastaturtasten, Mausrad
- Ziel frei belegbar: Mausklick, Tastendruck oder Mausrad-Schritt
- Modus **Halten** (klickt, solange der Auslöser gedrückt wird) oder **Umschalten**
- Tempo in Millisekunden oder Klicks/Sekunde, optional mit zufälliger Abweichung (± %)
- Einfacher Klick oder Doppelklick; Endlosschleife oder feste Anzahl
- Klickposition: aktuelle Mausposition oder feste Bildschirmkoordinate
- Mehrere Profile, dauerhaft gespeichert unter `%APPDATA%\AutoClicker\settings.json`
- Not-Aus-Taste (Standard: F8), in jedem Zustand aktiv
- Zuverlässig: keine hängenbleibenden Tasten, eigene gesendete Eingaben werden ignoriert,
  Klicks über dem eigenen Fenster werden unterdrückt

## Bauen

```
dotnet build
```

Ergebnis: `src/AutoClicker/bin/Debug/net9.0-windows/AutoClicker.exe`.

Release als einzelne EXE:

```
dotnet publish src/AutoClicker -c Release -r win-x64 --self-contained -p:PublishSingleFile=true
```

## Hinweis: Administrator-Grenze (UIPI)

Die App läuft ohne Administratorrechte (`asInvoker`). Die Windows-Security-Schicht UIPI
blockiert Maus- und Tastatureingaben in Fenster von Prozessen, die **als Administrator**
gestartet wurden (z. B. Task-Manager oder erhöhte Programme). Auf solche Fenster kann der
AutoClicker ohne elevation nicht wirken – das ist eine bekannte Windows-Grenze, kein Fehler.
