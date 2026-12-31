# TheosModLoader

Modloader und Mod-Manager für **TCG Card Shop Simulator** (Windows, Steam). Lädt eigene Mods und BepInEx-5-Mods.

Inoffizielles Fan-Projekt, nicht von OPNeonGames.

**[Neueste Version herunterladen](https://github.com/Artithefax/TheosModLoader/releases/latest/download/TheosModLoader-win-x64.zip)**

![TheosModLoader mit zwei Mods](screenshots/mods.png)

## Installieren

1. `TheosModLoader-win-x64.zip` in einen eigenen Ordner entpacken, nicht in den Spielordner.
2. `TheosModLoader.exe` starten. Windows kann warnen, weil das Programm nicht signiert ist:
   „Weitere Informationen“, dann „Trotzdem ausführen“.
3. Das Spiel beenden und unter „Einstellungen“ den Loader installieren.
4. Mods als Datei wählen oder ins Fenster ziehen und auf „Spielen“ klicken.

Im Spiel öffnet **F8** die Modliste. Das Log liegt in `<Spiel>\ShopLoader\logs\latest.log`.
Entfernen geht unter „Einstellungen“, Mods und Spielstände bleiben erhalten.

## Was der Manager kann

- Findet das Spiel über Steam, installiert und aktualisiert den Loader und bei Bedarf BepInEx 5.
- Installiert eigene Mods (`mod.json`) und BepInEx-Mods aus ZIP, 7z, RAR oder DLL. MelonLoader-Mods gehen nicht.
- **Katalog:** Mod-Liste aus [catalog/catalog.json](catalog/README.md). Mods mit GitHub-Release installiert und aktualisiert der
  Manager direkt, bei Nexus-Mods öffnet er die Seite. Die Mods bleiben bei ihren Autoren und sind nicht geprüft.
- **Diagnose:** zeigt nach dem Spielen je Mod „läuft“, „Fehler“ oder „nicht geladen“ mit Grund, dazu fehlende
  Abhängigkeiten und doppelte Plugins.
- **Fehlersuche:** schaltet nacheinander Hälften der Mods aus, bis der Verursacher feststeht.
- **Profile** für verschiedene Mod-Zusammenstellungen, Suche und Sortierung.
- **Mod-Einstellungen** (BepInEx-`.cfg` und `config.json`) direkt bearbeiten.
- **Spielstände:** Der Loader sichert sie bei jedem Spielstart samt den Speicherdateien der Mods. Im Manager siehst du Tag, Level und Geld, sicherst per Knopf und holst einzelne Spielstände zurück.
- **Selbst-Update** über GitHub, mit Prüfung der SHA-256-Summe.

**Nexus Mods:** Direktes Installieren von Nexus-Links, Kollektionen und Nexus-Updates ist in der öffentlichen Version aus,
bis Nexus Mods das Programm registriert hat. Mods lassen sich solange auf der Website herunterladen und ins Fenster ziehen.
Die Anmeldung läuft dann im Browser über OAuth 2 mit PKCE (`src/ShopLoader.Manager/Core/NexusAuth.cs`), prüfbar mit `--test-auth`.

## Selbst bauen

Nötig sind das .NET SDK 8 oder neuer und das installierte Spiel, dessen DLLs beim Bauen gebraucht werden.

```powershell
powershell -ExecutionPolicy Bypass -File tools\build.ps1 -GamePath "X:\...\TCG Card Shop Simulator"
```

Das Ergebnis liegt in `dist\`, das Release-Paket in `dist\TheosModLoader-win-x64.zip`. Statt `-GamePath` geht auch eine Datei
`GamePath.props.user`:

```xml
<Project><PropertyGroup><GamePath>X:\Pfad\TCG Card Shop Simulator</GamePath></PropertyGroup></Project>
```

Spiel- und Unity-DLLs gehören nicht ins Repo und nicht in Releases.

## Aufbau

| Teil | Aufgabe |
| --- | --- |
| `winhttp.dll` + `doorstop_config.ini` | Unity Doorstop, lädt `ShopLoader.Bootstrap.dll` beim Spielstart |
| `src/ShopLoader.Bootstrap` | `Doorstop.Entrypoint.Start()`, findet und startet den Kern |
| `src/ShopLoader.Core` | Mods finden, Abhängigkeiten sortieren, laden, Fehler isolieren, Logs, Modliste (F8) |
| `src/ShopLoader.API` | Öffentliche API für Modder: `Mod`, `ModContext`, `ILog`, `ShopLoaderApi` |
| `examples/HelloMod` | Beispielmod mit Harmony-Patch |

`ShopLoader` war der Arbeitsname des Projekts. Ordner, DLLs und die Programmierschnittstelle heißen weiter so,
damit Mods, Einstellungen und Spielstände gültig bleiben.

Im Spielordner nach der Installation:

```
Card Shop Simulator.exe
winhttp.dll, doorstop_config.ini
ShopLoader\core\   (Loader-DLLs)
ShopLoader\config\ (Einstellungen pro Mod)
ShopLoader\logs\   (latest.log, previous.log)
Mods\<mod-id>\mod.json + DLL + Assets
```

## Einen Mod schreiben

```csharp
public sealed class MyMod : ShopLoader.Mod
{
    public override void OnLoad()        { Log.Info("geladen"); Context.Harmony.PatchAll(); }
    public override void OnGameReady()   { }
    public override void OnSceneLoaded(string scene) { }
    public override void OnUpdate()      { }
    public override void OnGUI()         { }
    public override void OnGameSaved()   { }
    public override void OnQuit()        { }
}
```

`mod.json`:

```json
{
  "id": "mymod",
  "name": "My Mod",
  "version": "1.0.0",
  "authors": ["Du"],
  "assembly": "MyMod.dll",
  "entryPoint": "MyMod.MyMod",
  "dependencies": { "andere-mod": "1.2.0" },
  "loadAfter": ["noch-ein-mod"],
  "loaderVersion": "0.1.0"
}
```

Eine leere Datei `.disabled` im Mod-Ordner schaltet den Mod ab.

## Einstellungen

```csharp
var overlay = Context.Config.Bind("Overlay anzeigen", true, "Beschreibung");
var speed   = Context.Config.Bind("Tempo", 1.5f, "Faktor", 0.5f, 5f);   // mit Bereich = Schieberegler
if (overlay.Value) { ... }
overlay.Changed += v => Log.Info("neu: " + v);
```

Gespeichert in `ShopLoader\config\<mod-id>\config.json`, im Spiel unter F8 > Einstellungen änderbar.
Unterstützt: bool, int, float, double, string, Enums.

## Eigene Karten

Ohne Code: Ordner `cards\` im Mod mit JSON-Dateien (eine Karte oder eine Liste pro Datei), Bilder daneben.
Beispiel: `examples\ExampleCards`.

```json
{
  "id": "glutfuchs",
  "name": "Glutfuchs",
  "description": "Ein Fuchs aus Funken.",
  "artist": "Du",
  "set": "Tetramon",
  "rarity": "Epic",
  "element": "Fire",
  "image": "images/glutfuchs.png",
  "stats": { "hp": 80, "strength": 24, "vitality": 14, "spirit": 18, "magic": 30, "speed": 26 },
  "translations": { "en": { "name": "Ember Fox", "description": "A fox made of sparks." } }
}
```

| Feld | Werte |
| --- | --- |
| `set` | `Tetramon` (erscheint auch in Destiny und Ascension), `Ghost`, `Megabot`, `FantasyRPG`, `CatJob` |
| `rarity` | `Common`, `Rare`, `Epic`, `Legendary` |
| `element` | `Fire`, `Earth`, `Water`, `Wind` |
| `image` | PNG oder JPG relativ zum Mod-Ordner, quadratisch empfohlen (z. B. 512x512) |

Mit Code geht dasselbe in `OnLoad` per `Context.RegisterCard(new CardDefinition { ... })`.

Eigene Karten kommen automatisch in Packs (nach Seltenheit), ins Sammelalbum und bekommen Marktpreise.
Jede Karte erhält eine feste Spiel-ID ab 100000, gespeichert in `ShopLoader\config\card_ids.json`.
Diese Datei nicht löschen, sonst landen gesammelte Karten bei der falschen Karte.
Fehlt später ein Kartenmod, zeigt das Spiel an seiner Stelle eine Platzhalterkarte, damit die anderen Karten
im Spielstand an ihrem Platz bleiben.

## Spielstände

Mod-Karten landen nicht im Spielstand des Spiels. Beim Speichern löst TheosModLoader alles, was zu Mod-Karten
gehört (Album, Preise, Regale, Lager, Decks, Kunden, benotete Karten), kurz heraus und schreibt es in eine
eigene Datei neben den Spielstand:

    %USERPROFILE%\AppData\LocalLow\OPNeonGames\Card Shop Simulator\ShopLoader\slot<N>.json

Der Spielstand selbst enthält nur Daten des Originalspiels. Folgen:

- Ohne TheosModLoader lädt der Spielstand normal, nur ohne Mod-Karten. Mit TheosModLoader sind sie wieder da.
- Ein Spiel-Update, das neue Karten einfügt, verschiebt keine Mod-Karten mehr. Sie werden über ihre
  Mod-ID (`mod:karte`) gefunden, nicht über Speicherplätze.
- Passt die Datei nicht zum Spielstand (z. B. wenn das Spiel seine eigene Sicherung lädt), wird sie nicht
  geladen und beim nächsten Speichern als `slot<N>.nicht-geladen-<Zeit>.json` aufgehoben.
- Ältere Spielstände (vor 0.3.0) mit Mod-Karten werden beim ersten Speichern umgestellt.

### Sicherungen

Bei jedem Spielstart packt TheosModLoader den Speicherordner nach `ShopLoader\backups\<Zeit>.zip`, wenn seit der
letzten Sicherung gespeichert wurde. Darin sind auch die Dateien, die andere Mods dort ablegen
(z. B. `Basement_Save1.json`), aber keine Logs. Die letzten 20 automatischen Sicherungen bleiben (im Manager einstellbar).

Im Manager unter „Spielstände“:

- **Jetzt sichern** legt eine benannte Sicherung an. Benannte Sicherungen (`<Zeit> <Name>.zip`) werden nie automatisch gelöscht.
- **Zurückholen** setzt einen einzelnen Spielstand oder alle zurück. Der jetzige Stand wird vorher gesichert
  (die letzten 5 davon bleiben). Das Spiel muss dafür beendet sein.
- Dateien, die zu keinem bestimmten Spielstand gehören (z. B. ID-Listen von Mods), werden nur ergänzt, wenn sie fehlen.
- Sicherungen bis 0.6 sind Ordner ohne die Dateien anderer Mods. Sie lassen sich weiter zurückholen.

Zum Prüfen beim Entwickeln: `TheosModLoader.exe --test-saves` (arbeitet in einem Wegwerf-Ordner).

## BepInEx-Mods

BepInEx 5 lädt der Manager bei Bedarf herunter. Unity Doorstop startet den Loader, der Loader startet danach BepInEx.
Ist BepInEx aktiv, benutzen alle Mods dessen Harmony (HarmonyX), damit nicht zwei Kopien dieselben Methoden patchen.
BepInEx-Mods liegen so in `BepInEx\plugins`, wie ihr Archiv es vorsieht. Abschalten: Schalter im Manager oder die
Datei `ShopLoader\bepinex.disabled`.

## Bekannte Grenzen

- Mods laden nach der ersten Szene (Startup). Für fast alles reicht das.
- Eigene Karten gehen nur in bestehende Sets.
- Entwickelt für Windows mit Steam und Spielversion 1.07. Version 0.5.0 ist dort noch nicht getestet, ihre Vorgänger 0.4.x liefen.
- Die Oberfläche gibt es nur auf Deutsch.

## Lizenz

[MIT](LICENSE). Mitgelieferte Bausteine wie [Harmony](https://github.com/pardeike/Harmony) (MIT) und
[Avalonia](https://github.com/AvaloniaUI/Avalonia) (MIT) stehen in [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt).
[Unity Doorstop](https://github.com/NeighTools/UnityDoorstop) und [BepInEx](https://github.com/BepInEx/BepInEx)
(beide LGPL 2.1) sind nicht enthalten, der Manager lädt sie von GitHub.
