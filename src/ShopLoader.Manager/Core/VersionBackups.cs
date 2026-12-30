using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ShopLoader.Manager.Core
{
    /// <summary>
    /// Ältere Versionen einer Mod, damit ein Update rückgängig gemacht werden kann.
    /// BepInEx-Mods: vor jedem Update werden ihre Dateien und ihr Eintrag nach ShopLoader\manager\versions\&lt;key&gt;\&lt;Zeit&gt;\ kopiert.
    /// ShopLoader-Mods: der Installer verschiebt den alten Ordner ohnehin nach manager\backups\&lt;id&gt;-&lt;Zeit&gt;.
    /// </summary>
    public sealed class VersionBackups
    {
        private const int Keep = 2;
        private readonly ModLibrary _lib;
        public VersionBackups(ModLibrary lib) { _lib = lib; }

        private string Root => Path.Combine(_lib.ManagerDir, "versions");
        private string DirFor(string key) => Path.Combine(Root, ModInstaller.SafeName(key));

        public sealed class Snapshot
        {
            public string Dir { get; init; }
            public string Version { get; init; }
            public DateTime Time { get; init; }
            public string Label => (string.IsNullOrEmpty(Version) ? "vorige Version" : "v" + Version.TrimStart('v', 'V')) + $" (vom {Time:dd.MM.yyyy HH:mm})";
        }

        /// <summary>Sichert den aktuellen Stand einer BepInEx-Mod (vor einem Update).</summary>
        public void SnapshotRecord(ModRecord r)
        {
            var store = new RecordStore(_lib);
            string dir = Path.Combine(DirFor(r.Key), DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss-fff"));
            for (int i = 2; Directory.Exists(dir); i++) dir = Path.Combine(DirFor(r.Key), DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss-fff") + "-" + i);
            foreach (string rel in r.Files)
            {
                string src = r.Enabled ? store.LivePath(rel) : store.DisabledPath(r, rel);
                if (!File.Exists(src)) continue;
                string dst = Path.Combine(dir, "files", rel.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(dst));
                File.Copy(src, dst, true);
            }
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "record.json"), JsonSerializer.Serialize(r, new JsonSerializerOptions { WriteIndented = true }));
            foreach (var old in new DirectoryInfo(DirFor(r.Key)).GetDirectories().OrderByDescending(d => d.Name).Skip(Keep))
                LoaderSetup.TryDelete(old.FullName);
        }

        public Snapshot Latest(InstalledMod mod)
        {
            try
            {
                if (mod.Record != null)
                {
                    var d = Directory.Exists(DirFor(mod.Record.Key)) ? new DirectoryInfo(DirFor(mod.Record.Key)).GetDirectories()
                        .Where(x => File.Exists(Path.Combine(x.FullName, "record.json"))).OrderByDescending(x => x.Name).FirstOrDefault() : null;
                    if (d == null) return null;
                    var rec = JsonSerializer.Deserialize<ModRecord>(File.ReadAllText(Path.Combine(d.FullName, "record.json")));
                    return new Snapshot { Dir = d.FullName, Version = rec?.Meta?.Version, Time = File.GetLastWriteTime(Path.Combine(d.FullName, "record.json")) };
                }
                if (mod.Kind == ModKind.ShopLoader && mod.Id != null && Directory.Exists(_lib.BackupDir))
                {
                    var rx = new Regex("^" + Regex.Escape(mod.Id) + @"-\d{4}-\d\d-\d\d_\d\d-\d\d-\d\d$");
                    var d = new DirectoryInfo(_lib.BackupDir).GetDirectories().Where(x => rx.IsMatch(x.Name) && File.Exists(Path.Combine(x.FullName, "mod.json")))
                        .OrderByDescending(x => x.Name).FirstOrDefault();
                    if (d == null) return null;
                    return new Snapshot { Dir = d.FullName, Version = ModLibrary.ReadManifest(Path.Combine(d.FullName, "mod.json"))?.Version, Time = d.CreationTime };
                }
            }
            catch { }
            return null;
        }

        /// <summary>Stellt die zuletzt gesicherte Version wieder her. Der jetzige Stand wird vorher selbst gesichert, man kann also zurückwechseln.</summary>
        public string Restore(InstalledMod mod)
        {
            var snap = Latest(mod) ?? throw new InvalidOperationException("Für diese Mod ist keine ältere Version gesichert.");
            if (mod.Record != null)
            {
                var store = new RecordStore(_lib);
                var cur = mod.Record;
                var old = JsonSerializer.Deserialize<ModRecord>(File.ReadAllText(Path.Combine(snap.Dir, "record.json")));
                bool enabled = cur.Enabled;
                SnapshotRecord(cur);
                var all = store.All();
                // Dateien der jetzigen Version, die die alte nicht hatte, weg (falls von keiner anderen Mod benutzt)
                var oldSet = new HashSet<string>(old.Files, StringComparer.OrdinalIgnoreCase);
                foreach (string rel in cur.Files.Where(f => !oldSet.Contains(f)))
                {
                    string p = enabled ? store.LivePath(rel) : store.DisabledPath(cur, rel);
                    if (File.Exists(p) && !(enabled && store.UsedByOther(cur, rel, all))) File.Delete(p);
                }
                string files = Path.Combine(snap.Dir, "files");
                foreach (string rel in old.Files)
                {
                    string src = Path.Combine(files, rel.Replace('/', Path.DirectorySeparatorChar));
                    if (!File.Exists(src)) continue;
                    string dst = enabled ? store.LivePath(rel) : store.DisabledPath(cur, rel);
                    Directory.CreateDirectory(Path.GetDirectoryName(dst));
                    File.Copy(src, dst, true);
                }
                old.Key = cur.Key;
                old.Enabled = enabled;
                if (old.Meta != null && cur.Meta != null) old.Meta.Collections = cur.Meta.Collections;
                store.Save(old);
                LoaderSetup.TryDelete(snap.Dir);
                ModLibrary.DeleteEmptyDirs(_lib.PluginsDir);
                return snap.Label;
            }
            if (mod.Kind == ModKind.ShopLoader)
            {
                string target = mod.Directory;
                bool disabled = File.Exists(Path.Combine(target, ".disabled"));
                string keep = Path.Combine(_lib.BackupDir, $"{mod.Id}-{DateTime.Now:yyyy-MM-dd_HH-mm-ss}");
                if (Directory.Exists(target)) Directory.Move(target, keep);
                Directory.Move(snap.Dir, target);
                string flag = Path.Combine(target, ".disabled");
                if (disabled && !File.Exists(flag)) File.WriteAllText(flag, "Vom TheosModLoader abgeschaltet");
                if (!disabled && File.Exists(flag)) File.Delete(flag);
                return snap.Label;
            }
            throw new InvalidOperationException("Für diese Mod ist keine ältere Version gesichert.");
        }
    }
}
