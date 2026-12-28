# YF AppCenter

[![Release](https://img.shields.io/github/v/release/YannikFroehlich/YFAppCenter?label=Release)](https://github.com/YannikFroehlich/YFAppCenter/releases/latest)
![Plattform](https://img.shields.io/badge/Plattform-Windows%2011%20x64-0078D6)

Ein Launcher für Windows 11, der installierte Spiele aller gängigen Launcher und eigene Programme an einem Ort sammelt. Die Spielerkennung kommt aus [YFTimeTracker](https://github.com/YannikFroehlich/YFTimeTracker), damit beide Programme dieselben Spiele finden.

## Funktionen

- Erkennt installierte Spiele von Steam, Epic Games, GOG, Xbox/Microsoft Store, Battle.net, Ubisoft Connect, EA app und den übrigen Launchern, die YFTimeTracker kennt
- Eigene Programme, Spiele und Verknüpfungen per Drag & Drop, als Datei oder gesammelt aus dem Startmenü hinzufügen
- Schnellstarter: Strg+Alt+Y öffnet überall ein kleines Suchfenster, auch wenn die App im Infobereich liegt
- Tolerante Suche: „gta“ findet Grand Theft Auto, kleine Tippfehler stören nicht
- Details je App: Spielzeit mit Verlauf der letzten 14 Tage, Speicherplatz, Ablageort (über das Kachelmenü)
- Scrollen mit der mittleren Maustaste wie im Browser: klicken oder gedrückt halten
- Eigenes Design mit Akzentfarbe nach Wahl oder passend zum Cover, Kacheln in drei Größen (Strg+Mausrad)
- Startseite mit großer Bühne, „Läuft gerade“, „Zuletzt gestartet“, „Meistgespielt“ und Favoriten
- Titelbilder, Banner und Schriftzüge aus dem Steam-Cache bzw. Steam-Shop, auch für Spiele anderer Launcher; eigene Cover-Bilder möglich
- Eigene Kategorien, Favoriten, Umbenennen, Startziel ändern, Einträge ausblenden
- Listen nach Name, zuletzt gestartet oder Spielzeit sortieren und nach Launcher filtern
- „Was spiel ich?“: Knopf für ein zufälliges Spiel
- Battle.net-Spiele starten direkt über Battle.net
- Zeigt, was gerade läuft, und kann laufende Spiele beenden
- Erkannte Spiele über ihren Launcher oder ihr Deinstallationsprogramm deinstallieren
- Spielzeit aus YFTimeTracker, falls installiert (nur lesend), mit Rangliste für diese Woche, diesen Monat und insgesamt
- Bibliothek mit Favoriten, Kategorien, eigenen Einträgen und Covern als .zip sichern und auf einem anderen PC wiederherstellen
- Bedienung per Xbox-Controller und Tastatur (Suche, Enter startet den ersten Treffer, LB/RB wechselt den Bereich, kurzes Vibrieren beim Spielstart)
- Vollbild per F11 oder Knopf; optional direkt im Vollbild starten, auch beim Windows-Start
- Infobereich-Symbol mit den zuletzt gestarteten Apps, optional mit Windows starten
- Automatische Updates über die GitHub-Releases
- Store: meine anderen Windows-Programme (YFRemote, YFTimeTracker, …) mit einem Klick installieren und aktualisieren, dieselben wie auf [apps.yfserver.de](https://apps.yfserver.de), mit Beschreibung und Bildern; prüft jeden Installer per SHA-256. Neu Installiertes steht gleich in der Bibliothek, private Programme erscheinen nach der Anmeldung. Gibt es für installierte Programme neue Versionen, zeigt das Store-Symbol einen Punkt; liegt die App im Infobereich, meldet sie sich einmal pro Version (abschaltbar)

## Installation

`YFAppCenter-Setup.exe` aus dem [neuesten Release](https://github.com/YannikFroehlich/YFAppCenter/releases/latest) herunterladen und ausführen. Das Setup fragt nach dem Installationsordner, legt Verknüpfungen an und installiert bei Bedarf die .NET-Desktop-Laufzeit 10 mit. Deinstalliert wird über „Einstellungen → Apps“.

Bibliothek, Cover und Verknüpfungskopien liegen unter `%LocalAppData%\YFAppCenter`.

## Entwicklung

Voraussetzungen: Windows 11 x64 und das .NET 10 SDK. YFTimeTracker ist als Git-Submodul eingebunden, daher rekursiv klonen:

```powershell
git clone --recursive https://github.com/YannikFroehlich/YFAppCenter.git
dotnet test YFAppCenter.Tests
dotnet run --project YFAppCenter
```

Bei einem bestehenden Klon ohne Submodul: `git submodule update --init`.

### Aussehen und Tempo

Farben und Bedienelemente stehen in [Theme.xaml](YFAppCenter/Theme.xaml), bewusst ohne das Fluent-Design von WPF. Die Bibliothek ist eine virtualisierte Liste ([MainWindow.Rows.cs](YFAppCenter/MainWindow.Rows.cs)); Bilder und Symbole laden im Hintergrund, sobald eine Kachel sichtbar wird. Damit die App im Leerlauf nichts kostet: keine Animation, die ohne Zutun weiterläuft, und keine Grafikeffekte.

## Releases

Jeder Push auf `main` baut, testet und veröffentlicht automatisch eine neue Version ([release.yml](.github/workflows/release.yml), [New-Release.ps1](scripts/New-Release.ps1)); installierte Apps aktualisieren sich daraufhin selbst. Änderungen nur an Tests oder Markdown-Dateien lösen kein Release aus, ebenso `[skip ci]` in der Commit-Nachricht.

Lokal ein Setup bauen, ohne etwas zu veröffentlichen:

```powershell
.\scripts\New-Release.ps1 -NoUpload
```
