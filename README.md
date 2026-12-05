# Game Launcher

Ein Launcher für Windows, der alle installierten Spiele aus Steam, Epic Games und Riot in einer gemeinsamen Bibliothek zeigt. Du öffnest nur noch dieses eine Programm. Die Store-Clients laufen bei Bedarf im Hintergrund.

## Was er kann

- **Eine Liste für alles:** Spiele aus allen Stores stehen nebeneinander, ohne Trennung nach Anbieter.
- **Zwei Ansichten:** Kacheln mit Covern oder eine Liste mit der Seite des gewählten Spiels daneben.
- **Konsolenmodus:** Vollbild wie auf einer Konsole, ganz mit dem Controller bedienbar. Er zeigt nur Spiele, die sich mit Controller spielen lassen.
- **Spielseite:** Startknopf, Spielzeit, letzte Sitzungen und Angaben wie Genre, Bewertung und Größe.
- **Schnell finden:** Suche, Favoriten, Filter und Sortierung nach Name oder „zuletzt gespielt“.
- **Spiele beenden:** erst höflich wie mit dem X des Fensters, auf Wunsch auch erzwungen. Riot-Spiele sind davon ausgenommen.
- **Spielzeit:** Der Launcher zählt mit, solange er läuft, auch ohne Fenster im Infobereich.
- **Eigene Spiele:** Jede EXE lässt sich hinzufügen.
- **Updates:** Der Launcher meldet neue Versionen und installiert sie nach einem Klick.
- **Cover:** vom Store, aus einer eigenen Bilddatei oder von [SteamGridDB](https://www.steamgriddb.com) mit kostenlosem API-Key.

## Installieren

Voraussetzung ist Windows 10 (ab Version 1809) oder Windows 11 mit 64 Bit. .NET muss nicht installiert sein. Die Store-Clients deiner Spiele müssen installiert und dort musst du angemeldet sein.

Die fertigen Dateien gibt es unter [Releases](https://github.com/jokerjas-bot/Game-Launcher/releases/latest).

| Datei | Wofür |
| --- | --- |
| `GameLauncher-Setup-<Version>.exe` | Empfohlen. Installiert nur für dein Benutzerkonto, ohne Administratorrechte. |
| `GameLauncher-<Version>-portabel.exe` | Einzelne Datei ohne Installation. Einfach starten. |

**Warnung beim ersten Start:** Die Dateien sind nicht digital signiert. Windows kann deshalb „Der Computer wurde durch Windows geschützt“ melden. Über „Weitere Informationen“ und „Trotzdem ausführen“ geht es weiter. Mach das nur bei Dateien, deren Herkunft du kennst.

**Aktualisieren:** Gibt es eine neue Version, erscheint oben neben „Bibliothek“ der Knopf „Update“. Nach deinem Klick lädt der Launcher den Installer, prüft ihn und öffnet sich in der neuen Version. Deine Daten bleiben erhalten. Die portable EXE führt stattdessen zur Download-Seite und wird von Hand ersetzt.

**Deinstallieren:** über die Windows-Einstellungen unter „Apps“. Dabei wirst du gefragt, ob auch deine Daten gelöscht werden sollen. Deine Spiele bleiben in jedem Fall installiert.

## Bedienung

| Aktion | Wirkung |
| --- | --- |
| Klick auf eine Kachel | Öffnet die Spielseite |
| Klick in der Liste | Zeigt die Spielseite rechts |
| Doppelklick oder Enter in der Liste | Startet das Spiel |
| Rechtsklick auf ein Spiel | Menü mit Favorit, Cover, Ordner, Ausblenden und Store-Client |
| Strg+F | Suchen |
| F5 | Bibliothek neu einlesen |
| Esc | Dialog schließen oder Suche leeren |

### Konsolenmodus

Eingeschaltet wird er über das Controller-Symbol oben rechts. Der Launcher wechselt dann ins Vollbild und bleibt auch beim nächsten Start im Konsolenmodus, bis du im Menü „Zum Desktop-Modus“ wählst.

| Controller | Tastatur | Wirkung |
| --- | --- | --- |
| Links / rechts | Pfeiltasten | Spiel wählen, in der Detailansicht den Knopf wählen |
| A oder nach oben | Enter | Detailansicht öffnen: Die Reihe rückt nach unten, darüber stehen „Spielen“, „Favorit“ und die Spielzeit |
| A in der Detailansicht | Enter | Gewählten Knopf drücken, also z. B. spielen oder ein laufendes Spiel beenden |
| B oder nach unten | Rücktaste | Zurück zur Reihe, Menü oder Rückfrage schließen |
| Y | F | Favorit an oder aus |
| LB / RB | Q / E | Zwischen „Alle Spiele“ und „Favoriten“ wechseln |
| Menü-Taste | Esc | Menü mit Desktop-Modus, Neu einlesen, Tönen und Schließen |

Ein einzelner Druck auf A startet nie direkt ein Spiel. Beim Blättern geht so nichts aus Versehen los. Blättern, Bestätigen und Starten sind mit leisen Tönen hinterlegt. Im Menü lassen sie sich ausschalten.

- Gezeigt werden Spiele, für die Steam oder der Epic Store Controller-Unterstützung angibt. Fehlt die Angabe, etwa bei Riot oder bei manchen Epic-Spielen, gibst du das Spiel im Desktop-Modus per Rechtsklick mit „Im Konsolenmodus zeigen“ frei. Genauso nimmst du ein Spiel heraus.
- Unterstützt werden Xbox-Controller und alles, was sich bei Windows als solcher meldet. PlayStation-Controller funktionieren über Steam Input oder DS4Windows.
- Der Controller steuert den Launcher nur, solange er vorn ist. Läuft ein Spiel im Vordergrund, reagiert der Launcher nicht auf deine Eingaben. Nach dem Spielen kommt er von selbst wieder nach vorn.

Beim Schließen des Fensters läuft der Launcher im Infobereich weiter, damit er die Spielzeit erfassen kann. Ganz beenden lässt er sich dort per Rechtsklick. Beides ist in den Einstellungen änderbar, ebenso der Start mit Windows.

## Gut zu wissen

- **Riot-Spiele brauchen einen Klick mehr.** Riot hat den automatischen Start abgeschaltet. Der Launcher öffnet den Riot Client auf der Seite des Spiels, dort musst du auf „Play“ klicken.
- **Anmeldungen und Updates** laufen weiter über die Store-Clients. Über das Rechtsklickmenü öffnest du sie direkt beim Spiel.
- **Nicht jeder Store nennt alles.** Epic und Riot verraten keine bisherige Spielzeit. Sie beginnt dort mit dem, was der Launcher selbst erfasst.
- **Programme und Server** aus den Stores sind ausgeblendet. Im Filtermenü lassen sie sich anzeigen.

## Datenschutz und Sicherheit

- Der Launcher greift nicht in Spiele ein: keine Injection, kein Overlay, kein Zugriff auf den Speicher von Spielen. Das gilt besonders für VALORANT und Vanguard.
- Er meldet sich bei keinem Store an und speichert keine Zugangsdaten. Er liest nur Dateien und Einträge, die die Clients auf dem PC ablegen, und nutzt deren eigene Startbefehle.
- Bibliothek, Spielzeit und Einstellungen liegen nur auf deinem PC unter `%LOCALAPPDATA%\GameLauncher`.
- Bilder lädt er von den Servern der Stores und, falls du einen API-Key einträgst, von SteamGridDB. Dorthin gehen dann der Spieltitel oder die Steam-Nummer.
- Beim Start und einmal am Tag fragt er bei GitHub nach einer neuen Version. Übertragen wird nur die eigene Versionsnummer. Das lässt sich in den Einstellungen abschalten.
- Der API-Key wird von Windows für dein Benutzerkonto verschlüsselt gespeichert.

## Probleme lösen

| Problem | Lösung |
| --- | --- |
| Ein Spiel fehlt | F5 drücken. Hilft das nicht: im Filtermenü „Ausgeblendete anzeigen“ einschalten. |
| Ein Spiel startet nicht | Den Store-Client öffnen. Oft wartet dort eine Anmeldung oder ein Update. |
| „Steam ist noch nicht bereit“ | Bei Steam anmelden und das Spiel erneut starten. |
| Cover fehlt | Rechtsklick auf das Spiel, dann „Eigenes Cover wählen …“ oder „Cover online suchen …“. |
| Etwas anderes | Das Protokoll steht in `%LOCALAPPDATA%\GameLauncher\log.txt`. |

## Selbst bauen

Gebraucht wird das [.NET-8-SDK](https://dotnet.microsoft.com/download/dotnet/8.0), für den Installer zusätzlich [Inno Setup 6](https://jrsoftware.org/isinfo.php).

```powershell
# Starten
dotnet run --project src/GameLauncher.App

# Tests
dotnet test

# Installer und portable EXE nach "release" bauen
powershell -ExecutionPolicy Bypass -File tools/Build-Release.ps1
```

Die Versionsnummer steht in `Directory.Build.props`.

Damit der Launcher eine neue Version findet, braucht das Release auf GitHub eine Versionsmarke wie `v1.2.0` und die Datei `GameLauncher-Setup-1.2.0.exe` unter genau diesem Namen. Vorabversionen und Entwürfe werden nicht angeboten.

| Ordner | Inhalt |
| --- | --- |
| `src/GameLauncher.App` | Oberfläche (WPF) |
| `src/GameLauncher.Core` | Datenmodell, Datenbank, Cover, Spielzeit |
| `src/GameLauncher.Providers` | Ein Modul pro Store |
| `tests/GameLauncher.Tests` | Automatische Tests |
| `installer` | Skript für den Installer |
| `tools` | Release-Skript und Prüfprogramm für die Spiele-Erkennung |

Für einen weiteren Store genügt eine neue Klasse, die `IStoreProvider` umsetzt und in `App.xaml.cs` eingetragen wird.

---

Dies ist ein Hobbyprojekt. Es gehört nicht zu Valve, Epic Games oder Riot Games und wird von ihnen nicht unterstützt.
