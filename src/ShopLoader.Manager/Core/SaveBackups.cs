using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace ShopLoader.Manager.Core
{
    /// <summary>
    /// Sicherungen der Spielstände, die ShopLoader bei jedem Spielstart anlegt (ShopLoader\backups\&lt;Zeit&gt;\),
    /// und das Zurückspielen in den Speicherordner des Spiels.
    /// </summary>
    public sealed class SaveBackups
    {
        private static readonly Regex SlotRx = new Regex(@"^savedGames_Release(?:BackupFile)?(\d+)\.", RegexOptions.IgnoreCase);
        private static readonly Regex SideRx = new Regex(@"^slot(\d+)\.json$", RegexOptions.IgnoreCase);
        private readonly string _game;

        public SaveBackups(string game) { _game = game; }

        public string BackupRoot => Path.Combine(_game, "ShopLoader", "backups");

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

        public sealed class Backup
        {
            public string Dir { get; init; }
            public DateTime Time { get; init; }
            public List<int> Slots { get; init; }
            public long Bytes { get; init; }
            public string Note { get; init; }
        }

        public static int? SlotOf(string fileName)
        {
            var m = SlotRx.Match(fileName);
            return m.Success ? int.Parse(m.Groups[1].Value) : null;
        }

        public List<Backup> List()
        {
            var list = new List<Backup>();
            if (!Directory.Exists(BackupRoot)) return list;
            foreach (var d in new DirectoryInfo(BackupRoot).GetDirectories())
            {
                var files = d.GetFiles("savedGames_Release*");
                if (files.Length == 0) continue;
                DateTime t = d.CreationTime;
                if (DateTime.TryParseExact(d.Name.Length >= 19 ? d.Name.Substring(0, 19) : d.Name, "yyyy-MM-dd_HH-mm-ss", null, System.Globalization.DateTimeStyles.None, out var parsed)) t = parsed;
                list.Add(new Backup
                {
                    Dir = d.FullName,
                    Time = t,
                    Slots = files.Select(f => SlotOf(f.Name)).Where(s => s != null).Select(s => s.Value).Distinct().OrderBy(s => s).ToList(),
                    Bytes = files.Sum(f => f.Length),
                    Note = d.Name.Length > 20 ? d.Name.Substring(20) : null,
                });
            }
            return list.OrderByDescending(b => b.Time).ToList();
        }

        /// <summary>Sichert den jetzigen Stand im Speicherordner (vor einer Wiederherstellung).</summary>
        public string SafetyBackup()
        {
            string src = SaveDir;
            var files = Directory.Exists(src) ? Directory.GetFiles(src, "savedGames_Release*") : new string[0];
            if (files.Length == 0) return null;
            string target = Path.Combine(BackupRoot, DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss") + " vor Wiederherstellung");
            Directory.CreateDirectory(target);
            foreach (string f in files) File.Copy(f, Path.Combine(target, Path.GetFileName(f)), true);
            string side = Path.Combine(src, "ShopLoader");
            if (Directory.Exists(side))
            {
                Directory.CreateDirectory(Path.Combine(target, "ShopLoader"));
                foreach (string f in Directory.GetFiles(side, "*.json")) File.Copy(f, Path.Combine(target, "ShopLoader", Path.GetFileName(f)), true);
            }
            return target;
        }

        /// <summary>Spielt einen Slot (oder alle, slot = null) aus einer Sicherung zurück. Das Spiel muss beendet sein.</summary>
        public int Restore(Backup b, int? slot)
        {
            if (Game.IsRunning()) throw new InvalidOperationException("Bitte zuerst das Spiel beenden.");
            string dst = SaveDir;
            if (!Directory.Exists(dst)) throw new InvalidOperationException("Speicherordner des Spiels nicht gefunden: " + dst);
            int n = 0;
            var slots = slot != null ? new List<int> { slot.Value } : b.Slots;
            // Dateien des Slots, die es in der Sicherung nicht gibt (z. B. neuere .gd), entfernen, damit das Spiel nichts Gemischtes lädt
            foreach (string f in Directory.GetFiles(dst, "savedGames_Release*"))
            {
                int? s = SlotOf(Path.GetFileName(f));
                if (s != null && slots.Contains(s.Value) && !File.Exists(Path.Combine(b.Dir, Path.GetFileName(f)))) File.Delete(f);
            }
            foreach (string f in Directory.GetFiles(b.Dir, "savedGames_Release*"))
            {
                int? s = SlotOf(Path.GetFileName(f));
                if (s == null || !slots.Contains(s.Value)) continue;
                File.Copy(f, Path.Combine(dst, Path.GetFileName(f)), true);
                n++;
            }
            string side = Path.Combine(b.Dir, "ShopLoader");
            string sideDst = Path.Combine(dst, "ShopLoader");
            foreach (int s in slots)
            {
                string mine = Path.Combine(side, $"slot{s}.json");
                string live = Path.Combine(sideDst, $"slot{s}.json");
                if (File.Exists(mine)) { Directory.CreateDirectory(sideDst); File.Copy(mine, live, true); }
                else if (File.Exists(live)) File.Delete(live);
            }
            return n;
        }
    }
}
