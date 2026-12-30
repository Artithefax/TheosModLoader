using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace ShopLoader.Shared
{
    /// <summary>
    /// Aufbau der Spielstand-Sicherungen. Wird vom Loader (im Spiel) und vom Manager gemeinsam benutzt.
    ///
    /// Eine Sicherung ist eine ZIP-Datei in ShopLoader\backups:
    ///   "2026-12-30_22-46-35.zip"             automatisch, wird irgendwann aufgeräumt
    ///   "2026-12-30_22-46-35 Mein Name.zip"   benannt, wird nie automatisch gelöscht
    /// Bis 0.6 waren es Ordner mit demselben Namen und nur mit den Dateien des Spiels und von ShopLoader.
    /// Außer den Spielständen kommen auch die Dateien hinein, die Mods daneben ablegen (z. B. Basement_Save1.json).
    /// </summary>
    internal static class SaveFiles
    {
        public const string TimeFormat = "yyyy-MM-dd_HH-mm-ss";
        public const string InfoEntry = "_sicherung.txt";
        public const string SettingsFile = "backups.cfg";
        public const int DefaultKeep = 20;

        private static readonly Regex GameRx = new Regex(@"^savedGames_Release(?:BackupFile)?(\d+)\.", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        // Name_0.json, slot0.backup.json, ct_save_0_backup.txt, company_0.json.bak ... (das Spiel kennt die Plätze 0 bis 3)
        private static readonly Regex ModRx = new Regex(@"^.*[A-Za-z_\-](?<![_\-. ]v)([0-3])(?:[._\-](?:backup|bak))*\.[a-z]{2,4}(?:\.bak)?$|^([0-3])\.[a-z]{2,4}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex HashRx = new Regex(@"^[0-9a-f]{16,}\.", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex DirRx = new Regex(@"^(?:save)?[_\- ]?slot[_\- ]?([0-3])$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public static bool IsGameSave(string rel) => rel.IndexOf('/') < 0 && GameRx.IsMatch(rel);

        /// <summary>Zu welchem Speicherplatz eine Datei gehört (Pfad relativ zum Speicherordner, mit /). null = zu keinem bestimmten.</summary>
        public static int? SlotOf(string rel)
        {
            int cut = rel.LastIndexOf('/');
            string name = rel.Substring(cut + 1);
            if (cut < 0)
            {
                var g = GameRx.Match(name);
                if (g.Success) return int.Parse(g.Groups[1].Value);
            }
            else
            {
                foreach (string part in rel.Substring(0, cut).Split('/'))
                {
                    var d = DirRx.Match(part);
                    if (d.Success) return d.Groups[1].Value[0] - '0';
                }
            }
            if (HashRx.IsMatch(name)) return null;
            var m = ModRx.Match(name);
            if (!m.Success) return null;
            return (m.Groups[1].Success ? m.Groups[1] : m.Groups[2]).Value[0] - '0';
        }

        /// <summary>Gehört die Datei in eine Sicherung? Logs und Unity-Statistik nicht.</summary>
        public static bool Include(string rel)
        {
            if (rel.StartsWith("Unity/", StringComparison.OrdinalIgnoreCase) || rel.StartsWith("Crashes/", StringComparison.OrdinalIgnoreCase)) return false;
            string ext = Path.GetExtension(rel).ToLowerInvariant();
            return ext != ".log" && ext != ".vdf" && ext != ".tmp" && ext != ".dmp" && ext != ".exe" && ext != ".dll";
        }

        /// <summary>Alle zu sichernden Dateien, relativ zum Speicherordner und mit / getrennt.</summary>
        public static List<string> Files(string saveDir)
        {
            var list = new List<string>();
            if (!Directory.Exists(saveDir)) return list;
            string root = Path.GetFullPath(saveDir).TrimEnd('/', '\\');
            foreach (string f in Directory.GetFiles(root)) Add(list, root, f);
            foreach (string d in Directory.GetDirectories(root))
            {
                string name = Path.GetFileName(d);
                if (name.Equals("Unity", StringComparison.OrdinalIgnoreCase) || name.Equals("Crashes", StringComparison.OrdinalIgnoreCase)) continue;
                foreach (string f in Directory.GetFiles(d, "*", SearchOption.AllDirectories)) Add(list, root, f);
            }
            list.Sort(StringComparer.OrdinalIgnoreCase);
            return list;
        }

        private static void Add(List<string> list, string root, string file)
        {
            string rel = file.Substring(root.Length + 1).Replace('\\', '/');
            if (Include(rel)) list.Add(rel);
        }

        public static string FullPath(string root, string rel) => Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar));

        /// <summary>Kennzeichen des jetzigen Stands. Gleich = seit der letzten Sicherung wurde nicht gespeichert.</summary>
        public static string Fingerprint(string saveDir)
        {
            ulong h = 14695981039346656037UL;
            foreach (string rel in Files(saveDir))
            {
                if (SlotOf(rel) == null) continue;
                var fi = new FileInfo(FullPath(saveDir, rel));
                foreach (char c in rel + "|" + fi.Length + "|" + fi.LastWriteTimeUtc.Ticks + "\n")
                {
                    h ^= c;
                    h = unchecked(h * 1099511628211UL);
                }
            }
            return h.ToString("x16");
        }

        /// <summary>Schreibt eine Sicherung. Erst unter anderem Namen, damit nie eine halbe Sicherung in der Liste steht.</summary>
        public static void CreateZip(string saveDir, string zipPath)
        {
            var files = Files(saveDir);
            if (!files.Any(IsGameSave)) throw new InvalidOperationException("Im Speicherordner liegen keine Spielstände.");
            string tmp = zipPath + ".tmp";
            Directory.CreateDirectory(Path.GetDirectoryName(zipPath));
            try
            {
                string print = Fingerprint(saveDir);
                using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
                using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
                {
                    using (var w = new StreamWriter(zip.CreateEntry(InfoEntry, CompressionLevel.Fastest).Open(), new UTF8Encoding(false)))
                    {
                        w.WriteLine("format=1");
                        w.WriteLine("stand=" + print);
                    }
                    foreach (string rel in files) AddFile(zip, FullPath(saveDir, rel), rel);
                }
                if (Fingerprint(saveDir) != print) throw new IOException("Das Spiel hat während der Sicherung gespeichert. Bitte noch einmal sichern.");
                File.Move(tmp, zipPath);
            }
            catch
            {
                try { File.Delete(tmp); } catch { }
                throw;
            }
        }

        private static void AddFile(ZipArchive zip, string path, string rel)
        {
            FileStream src = null;
            for (int i = 0; ; i++)
            {
                try
                {
                    src = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    break;
                }
                catch (FileNotFoundException) when (SlotOf(rel) == null) { return; }
                catch (IOException) when (i < 5) { Thread.Sleep(200); }
            }
            using (src)
            {
                var entry = zip.CreateEntry(rel, CompressionLevel.Fastest);
                var time = File.GetLastWriteTime(path);
                if (time.Year >= 1980 && time.Year <= 2107) entry.LastWriteTime = time;
                using (var dst = entry.Open()) src.CopyTo(dst, 1 << 16);
            }
        }

        /// <summary>"stand=" aus einer Sicherung, null bei alten Ordnern oder unlesbaren Dateien.</summary>
        public static string ReadFingerprint(string zipPath)
        {
            try
            {
                using (var fs = File.OpenRead(zipPath))
                using (var zip = new ZipArchive(fs, ZipArchiveMode.Read))
                {
                    var e = zip.GetEntry(InfoEntry);
                    if (e == null) return null;
                    using (var r = new StreamReader(e.Open()))
                    {
                        string line;
                        while ((line = r.ReadLine()) != null)
                            if (line.StartsWith("stand=", StringComparison.Ordinal)) return line.Substring(6);
                    }
                }
            }
            catch
            {
                // unlesbar: wie "unbekannt" behandeln
            }
            return null;
        }

        // ---------------------------------------------------------------- Namen und Aufräumen

        /// <summary>Zerlegt "Zeit[ Name]" (ohne .zip). false = keine Sicherung.</summary>
        public static bool ParseName(string name, out DateTime time, out string note)
        {
            time = default(DateTime);
            note = null;
            if (name.Length < TimeFormat.Length) return false;
            if (!DateTime.TryParseExact(name.Substring(0, TimeFormat.Length), TimeFormat, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out time)) return false;
            string rest = name.Substring(TimeFormat.Length).Trim();
            note = rest.Length == 0 ? null : rest;
            return true;
        }

        /// <summary>Pfade der Sicherungen (ZIP-Dateien und alte Ordner), neueste zuerst.</summary>
        public static List<string> Backups(string root)
        {
            if (!Directory.Exists(root)) return new List<string>();
            return Directory.GetFiles(root, "*.zip").Concat(Directory.GetDirectories(root))
                .Where(p => ParseName(NameOf(p), out _, out _))
                .OrderByDescending(NameOf, StringComparer.Ordinal).ToList();
        }

        public static string NameOf(string path)
        {
            string n = Path.GetFileName(path);
            return n.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ? n.Substring(0, n.Length - 4) : n;
        }

        /// <summary>Löscht die ältesten Sicherungen mit genau diesem Namen (null = automatische), bis nur noch keep da sind.</summary>
        public static void Prune(string root, string note, int keep)
        {
            var old = Backups(root).Where(p => ParseName(NameOf(p), out _, out string n) && n == note).Skip(Math.Max(1, keep)).ToList();
            foreach (string p in old)
            {
                if (Directory.Exists(p)) Directory.Delete(p, true);
                else File.Delete(p);
            }
        }

        public static int ReadKeep(string configDir)
        {
            try
            {
                foreach (string line in File.ReadAllLines(Path.Combine(configDir, SettingsFile)))
                    if (line.StartsWith("behalten=", StringComparison.Ordinal) && int.TryParse(line.Substring(9), out int n) && n >= 1) return n;
            }
            catch
            {
                // keine Datei: Standardwert
            }
            return DefaultKeep;
        }

        public static void WriteKeep(string configDir, int keep)
        {
            Directory.CreateDirectory(configDir);
            File.WriteAllText(Path.Combine(configDir, SettingsFile), "# Wie viele automatische Spielstand-Sicherungen TheosModLoader behält\nbehalten=" + keep + "\n");
        }
    }
}
