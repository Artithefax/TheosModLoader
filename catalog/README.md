# Mod-Katalog

`catalog.json` ist die Liste im Tab „Katalog“ von TheosModLoader. Änderungen auf `main` erscheinen im Manager nach
wenigen Minuten, ein neuer Release ist dafür nicht nötig.

Hier stehen nur Links. **Mod-Dateien gehören nicht in dieses Repo**, sie bleiben beim jeweiligen Autor.
Ein Eintrag ist keine Prüfung: Mods sind Programme anderer Leute.

## Eintrag

```json
{
  "id": "stutterbegone",
  "name": "StutterBegone",
  "author": "dr-eldon",
  "summary": "Ein Satz, was die Mod macht.",
  "github": "dr-eldon/StutterBegone"
}
```

| Feld | Bedeutung |
| --- | --- |
| `id` | eindeutig, nur `a-z`, `0-9`, `-`, `_`, `.` |
| `name`, `author`, `summary` | Anzeige im Manager |
| `github` | `Besitzer/Repo`. Der Manager installiert die Datei aus dem neuesten Release. |
| `nexus` | Zahl aus dem Nexus-Link. Der Manager öffnet die Seite der Mod. |
| `asset` | optional, nur mit `github`: welche Datei aus dem Release, `*` als Platzhalter, z. B. `"MeineMod-*.zip"` |
| `requires` | optional: Liste von `id`s aus diesem Katalog, die die Mod braucht |

Es gilt entweder `github` oder `nexus`. Ohne `asset` nimmt der Manager die einzige ZIP-, 7z- oder RAR-Datei des Releases,
sonst die einzige DLL. Ist das nicht eindeutig, öffnet er die Release-Seite.
Fehlerhafte Einträge überspringt der Manager.
Prüfen geht mit `TheosModLoader.exe --check-catalog catalog\catalog.json` (Ausgabe in `catalog-check.txt` daneben).
