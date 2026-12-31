# Änderungen

## 0.8.0

- Vorbereitet: Anmeldung bei Nexus Mods im Browser (OAuth 2 mit PKCE) statt persönlichem API-Schlüssel. In der öffentlichen Version bleibt der Nexus-Zugang aus, bis Nexus das Programm registriert hat.
- Der Manager fragt Nexus nur noch auf einen Klick hin, nicht mehr beim Start.
- Kopierte Nexus-Links landen im Eingabefeld. Ohne weiteren Klick installiert der Manager sie nur, wenn das in den Einstellungen eingeschaltet ist.

## 0.7.0

- Tab „Spielstände“ ausgebaut: Tag, Level und Geld je Spielstand, „Jetzt sichern“ mit Namen, Umbenennen, Löschen, Importieren, Filter nach Spielstand.
- Sicherungen enthalten jetzt auch die Speicherdateien anderer Mods und sind ZIP-Dateien.
- Es bleiben 20 statt 10 automatische Sicherungen (einstellbar). Ohne neuen Spielstand entsteht keine neue Sicherung.

## 0.6.0

- Neuer Tab „Katalog“: Mod-Liste aus diesem Repo. Mods mit GitHub-Release installiert der Manager per Klick, Nexus-Mods öffnen ihre Seite.
- „Nach Updates suchen“ prüft Mods, die aus einem GitHub-Release installiert wurden.

## 0.5.0

- Erster öffentlicher Release. Das Projekt heißt jetzt TheosModLoader (vorher ShopLoader).
- Manager und Loader haben ab jetzt dieselbe Versionsnummer.
- Das direkte Installieren von Nexus-Links, Kollektionen und Nexus-Updates ist aus, bis Nexus Mods das Programm registriert hat.
