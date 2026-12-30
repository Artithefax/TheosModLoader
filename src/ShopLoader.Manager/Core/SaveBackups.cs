using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using ShopLoader.Shared;

namespace ShopLoader.Manager.Core
{
    /// <summary>
    /// Verwaltet die Sicherungen der Spielstände in ShopLoader\backups: anlegen, benennen, löschen, importieren und
    /// in den Speicherordner des Spiels zurückspielen. Der Loader legt bei jedem Spielstart selbst eine an.
    /// </summary>
    public sealed class SaveBackups
    {
        public const string SafetyNote = "vor Wiederherstellung";
        private const int KeepSafety = 5;
        private readonly string _game;

        public SaveBackups(string game) { _game = game; }

        public string BackupRoot => Path.Combine(_game, "ShopLoader", "backups");
        private string ConfigDir => Path.Combine(_game, "ShopLoader", "config");

        public int Keep
        {
            get => SaveFiles.ReadKeep(ConfigDir);
            set => SaveFiles.WriteKeep(ConfigDir, value);
        }

        /// <summary>Speicherordner des Spiels (Unity persistentDataPath).</summary>
        public static string SaveDir
        {
            get
            {
                string over = Environment.GetEnvironmentVariable("SHOPLOADER_SAVEDIR");
                if (!string.IsNullOrEmpty(over)) return over;
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "AppData", "LocalLow", "OPNeonGames", "Card Shop Simulator");
            }
        }

        public static string SlotName(int slot) => slot == 0 ? "Autospeicher" : $"Spielstand {slot}";

        public sealed class Backup
        {
            /// <summary>ZIP-Datei oder (bis 0.6) Ordner.</summary>
            public string Path { get; init; }
            public bool IsZip { get; init; }
            public DateTime Time { get; init; }
            public List<int> Slots { get; init; }
            public long Bytes { get; init; }
            /// <summary>Name. null = automatische Sicherung, die irgendwann aufgeräumt wird.</summary>
            public string Note { get; init; }
            /// <summary>Enthält auch die Speicherdateien der Mods (alte Ordner-Sicherungen nicht).</summary>
            public bool HasModFiles => IsZip;
        }

        /// <summary>Alle Sicherungen, neueste zuerst. Unlesbare Dateien stehen in broken.</summary>
        public List<Backup> List(List<string> broken = null)
        {
            var list = new List<Backup>();
            foreach (string p in SaveFiles.Backups(BackupRoot))
            {
                try
                {
                    var b = Open(p);
                    if (b != null) list.Add(b);
                }
                catch (Exception ex) when (ex is IOException || ex is InvalidDataException || ex is UnauthorizedAccessException)
                {
                    broken?.Add(System.IO.Path.GetFileName(p));
                }
            }
            return list;
        }

        private static Backup Open(string path)
        {
            if (!SaveFiles.ParseName(SaveFiles.NameOf(path), out var time, out string note)) return null;
            bool zip = File.Exists(path);
            List<string> names;
            long bytes;
            if (zip)
            {
                using var z = ZipFile.OpenRead(path);
                names = z.Entries.Select(e => e.FullName).ToList();
                bytes = new FileInfo(path).Length;
            }
            else
            {
                var files = new DirectoryInfo(path).GetFiles("*", SearchOption.AllDirectories);
                names = files.Select(f => System.IO.Path.GetRelativePath(path, f.FullName).Replace('\\', '/')).ToList();
                bytes = files.Sum(f => f.Length);
            }
            var slots = names.Where(SaveFiles.IsGameSave).Select(SaveFiles.SlotOf).Where(s => s != null).Select(s => s.Value).Distinct().OrderBy(s => s).ToList();
            return slots.Count == 0 ? null : new Backup { Path = path, IsZip = zip, Time = time, Note = note, Slots = slots, Bytes = bytes };
        }

        /// <summary>Macht aus einer Eingabe einen Namen, der in einen Dateinamen passt. null = nichts übrig.</summary>
        public static string CleanNote(string note)
        {
            if (note == null) return null;
            string s = new string(note.Select(c => c < 32 || "<>:\"/\\|?*".IndexOf(c) >= 0 ? ' ' : c).ToArray());
            s = string.Join(" ", s.Split(' ', StringSplitOptions.RemoveEmptyEntries));
            if (s.Length > 60) s = s.Substring(0, 60);
            s = s.Trim(' ', '.');
            return s.Length == 0 ? null : s;
        }

        private string FreePath(DateTime time, string note)
        {
            while (true)
            {
                string p = System.IO.Path.Combine(BackupRoot, time.ToString(SaveFiles.TimeFormat) + (note == null ? "" : " " + note) + ".zip");
                if (!File.Exists(p)) return p;
                time = time.AddSeconds(1);
            }
        }

        /// <summary>Sichert den jetzigen Stand. Benannte Sicherungen werden nie automatisch gelöscht.</summary>
        public string Create(string note)
        {
            string path = FreePath(DateTime.Now, CleanNote(note));
            SaveFiles.CreateZip(SaveDir, path);
            return path;
        }

        /// <summary>Gibt einer Sicherung einen Namen. Ohne Namen gilt sie wieder als automatisch.</summary>
        public void Rename(Backup b, string note)
        {
            note = CleanNote(note);
            if (note == b.Note) return;
            string target = System.IO.Path.Combine(BackupRoot, b.Time.ToString(SaveFiles.TimeFormat) + (note == null ? "" : " " + note) + (b.IsZip ? ".zip" : ""));
            if (File.Exists(target) || Directory.Exists(target)) throw new IOException("So heißt schon eine Sicherung aus derselben Sekunde.");
            if (b.IsZip) File.Move(b.Path, target);
            else Directory.Move(b.Path, target);
        }

        public void Delete(Backup b)
        {
            if (b.IsZip) File.Delete(b.Path);
            else Directory.Delete(b.Path, true);
        }

        /// <summary>Nimmt eine Sicherung von woanders auf, z. B. von einem anderen PC.</summary>
        public string Import(string file)
        {
            using (var z = ZipFile.OpenRead(file))
                if (!z.Entries.Any(e => SaveFiles.IsGameSave(e.FullName)))
                    throw new InvalidOperationException("In dieser ZIP-Datei liegt oben kein Spielstand (savedGames_Release...).");
            Directory.CreateDirectory(BackupRoot);
            bool known = SaveFiles.ParseName(SaveFiles.NameOf(file), out var time, out string note);
            string path = FreePath(known ? time : File.GetLastWriteTime(file), CleanNote(known ? note ?? "importiert" : SaveFiles.NameOf(file)) ?? "importiert");
            string tmp = path + ".tmp";
            File.Copy(file, tmp, true);
            File.Move(tmp, path);
            return path;
        }

        /// <summary>
        /// Setzt einen Platz (oder alle aus der Sicherung, slot = null) zurück. Vorher wird der jetzige Stand gesichert;
        /// klappt das nicht, passiert nichts. Dateien ohne festen Platz werden nur ergänzt, wenn sie fehlen: Darin
        /// merken sich Mods z. B. IDs, die auch für die anderen Plätze gelten.
        /// </summary>
        public (int Files, string Safety) Restore(Backup b, int? slot)
        {
            if (Game.IsRunning()) throw new InvalidOperationException("Bitte zuerst das Spiel beenden.");
            string dst = SaveDir;
            if (!Directory.Exists(dst)) throw new InvalidOperationException("Speicherordner des Spiels nicht gefunden: " + dst);
            var slots = slot != null ? new List<int> { slot.Value } : b.Slots;
            if (slots.Any(s => !b.Slots.Contains(s))) throw new InvalidOperationException("Dieser Spielstand ist nicht in der Sicherung.");

            Directory.CreateDirectory(BackupRoot);
            string stage = System.IO.Path.Combine(BackupRoot, ".zurueckholen");
            if (Directory.Exists(stage)) Directory.Delete(stage, true);
            try
            {
                // 1. Alles auspacken und prüfen, bevor am Speicherordner etwas passiert
                var files = Unpack(b, stage, rel => SaveFiles.SlotOf(rel) is int s ? slots.Contains(s) : b.HasModFiles && !File.Exists(SaveFiles.FullPath(dst, rel)));
                foreach (string rel in files.Where(SaveFiles.IsGameSave))
                    if (new FileInfo(SaveFiles.FullPath(stage, rel)).Length == 0) throw new InvalidDataException($"Die Sicherung ist beschädigt ({rel} ist leer).");

                // 2. Jetzigen Stand sichern
                string safety = SaveFiles.Files(dst).Any(SaveFiles.IsGameSave) ? Create(SafetyNote) : null;

                // 3. Dateien der Plätze ersetzen. Was es damals nicht gab, muss weg, sonst lädt das Spiel Gemischtes
                var keep = new HashSet<string>(files, StringComparer.OrdinalIgnoreCase);
                foreach (string rel in files)
                {
                    string target = SaveFiles.FullPath(dst, rel);
                    Directory.CreateDirectory(System.IO.Path.GetDirectoryName(target));
                    File.Copy(SaveFiles.FullPath(stage, rel), target, true);
                }
                foreach (string rel in SaveFiles.Files(dst))
                {
                    if (keep.Contains(rel) || !(SaveFiles.SlotOf(rel) is int s) || !slots.Contains(s)) continue;
                    bool ours = SaveFiles.IsGameSave(rel) || rel.StartsWith("ShopLoader/", StringComparison.OrdinalIgnoreCase);
                    if (ours || b.HasModFiles) File.Delete(SaveFiles.FullPath(dst, rel));
                }
                SaveFiles.Prune(BackupRoot, SafetyNote, KeepSafety);
                return (files.Count, safety);
            }
            finally
            {
                try { if (Directory.Exists(stage)) Directory.Delete(stage, true); } catch { }
            }
        }

        private static List<string> Unpack(Backup b, string stage, Func<string, bool> want)
        {
            var done = new List<string>();
            string root = System.IO.Path.GetFullPath(stage) + System.IO.Path.DirectorySeparatorChar;
            string Target(string rel)
            {
                string t = System.IO.Path.GetFullPath(SaveFiles.FullPath(stage, rel));
                if (!t.StartsWith(root, StringComparison.Ordinal)) throw new InvalidDataException("Die Sicherung enthält einen ungültigen Pfad: " + rel);
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(t));
                return t;
            }
            Directory.CreateDirectory(stage);
            if (b.IsZip)
            {
                using var z = ZipFile.OpenRead(b.Path);
                foreach (var e in z.Entries)
                {
                    string rel = e.FullName.Replace('\\', '/');
                    if (rel.EndsWith("/") || rel == SaveFiles.InfoEntry || !SaveFiles.Include(rel) || !want(rel)) continue;
                    e.ExtractToFile(Target(rel), true);
                    done.Add(rel);
                }
            }
            else
            {
                foreach (string rel in SaveFiles.Files(b.Path).Where(want))
                {
                    File.Copy(SaveFiles.FullPath(b.Path, rel), Target(rel), true);
                    done.Add(rel);
                }
            }
            return done;
        }
    }
}
