using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ShopLoader.Manager.Core
{
    /// <summary>
    /// Eine BepInEx-Mod, wie der Manager sie installiert hat: welche Dateien unter BepInEx\ zu ihr gehören.
    ///
    /// BepInEx-Mods werden genau so abgelegt, wie sie im Archiv liegen (wie bei Vortex). Viele Mods teilen sich
    /// Ordner, die andere Mods lesen, z. B. plugins\TextureReplacer\objects_textures (Texturpakete),
    /// plugins\Phone - Overhaul\App Images oder plugins\Real TCG Overhaul. Würden sie in einen eigenen Ordner
    /// pro Mod gesteckt, fände die lesende Mod sie nicht mehr. Deshalb merkt sich der Manager die Dateien einzeln.
    /// Liegt in ShopLoader\manager\mods\&lt;Key&gt;.json.
    /// </summary>
    public sealed class ModRecord
    {
        [JsonPropertyName("key")] public string Key { get; set; }
        [JsonPropertyName("enabled")] public bool Enabled { get; set; } = true;
        [JsonPropertyName("meta")] public ModMeta Meta { get; set; }
        /// <summary>Dateien relativ zu BepInEx\, mit "/" getrennt, z. B. "plugins/TextureReplacer/objects_textures/shop/a.png".</summary>
        [JsonPropertyName("files")] public List<string> Files { get; set; } = new List<string>();
    }

    public sealed class RecordStore
    {
        private readonly ModLibrary _lib;
        public RecordStore(ModLibrary lib) { _lib = lib; }

        public string Dir => Path.Combine(_lib.ManagerDir, "mods");

        /// <summary>Ordner unter plugins\, die andere Mods lesen und in die Pakete hineinlegen.</summary>
        private static readonly string[] KnownShared = { "TextureReplacer", "Phone - Overhaul", "Real TCG Overhaul" };

        /// <summary>Gehört ein Unterordner einer Mod eigentlich direkt nach plugins\ (weil eine andere Mod ihn liest)?</summary>
        public bool IsSharedFolder(string name, string selfFolder) =>
            !string.Equals(name, selfFolder, StringComparison.OrdinalIgnoreCase) &&
            (KnownShared.Contains(name, StringComparer.OrdinalIgnoreCase) || Directory.Exists(Path.Combine(_lib.PluginsDir, name)));
        public string DisabledRoot => Path.Combine(_lib.ManagerDir, "disabled");

        public List<ModRecord> All()
        {
            var list = new List<ModRecord>();
            if (!Directory.Exists(Dir)) return list;
            foreach (string f in Directory.GetFiles(Dir, "*.json"))
            {
                try
                {
                    var r = JsonSerializer.Deserialize<ModRecord>(File.ReadAllText(f));
                    if (r?.Key != null) list.Add(r);
                }
                catch
                {
                    // kaputter Eintrag: überspringen
                }
            }
            return list;
        }

        public ModRecord Get(string key) => All().FirstOrDefault(r => string.Equals(r.Key, key, StringComparison.OrdinalIgnoreCase));

        public void Save(ModRecord r)
        {
            Directory.CreateDirectory(Dir);
            r.Files = r.Files.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
            File.WriteAllText(Path.Combine(Dir, ModInstaller.SafeName(r.Key) + ".json"), JsonSerializer.Serialize(r, new JsonSerializerOptions { WriteIndented = true }));
        }

        public void Delete(ModRecord r)
        {
            string p = Path.Combine(Dir, ModInstaller.SafeName(r.Key) + ".json");
            if (File.Exists(p)) File.Delete(p);
        }

        public string LivePath(string rel) => Path.Combine(_lib.BepInExDir, rel.Replace('/', Path.DirectorySeparatorChar));
        public string DisabledPath(ModRecord r, string rel) =>
            Path.Combine(DisabledRoot, ModInstaller.SafeName(r.Key), rel.Replace('/', Path.DirectorySeparatorChar));

        public static string Rel(string root, string file) => Path.GetRelativePath(root, file).Replace('\\', '/');

        /// <summary>Gehört die Datei (aktiv) noch zu einer anderen eingeschalteten Mod?</summary>
        public bool UsedByOther(ModRecord self, string rel, List<ModRecord> all) =>
            all.Any(o => o.Enabled && !string.Equals(o.Key, self.Key, StringComparison.OrdinalIgnoreCase) &&
                         o.Files.Contains(rel, StringComparer.OrdinalIgnoreCase));

        public void SetEnabled(ModRecord r, bool enabled)
        {
            if (r.Enabled == enabled) return;
            var all = All();
            foreach (string rel in r.Files)
            {
                string live = LivePath(rel), off = DisabledPath(r, rel);
                if (enabled)
                {
                    if (!File.Exists(off)) continue;
                    Directory.CreateDirectory(Path.GetDirectoryName(live));
                    File.Move(off, live, true);
                }
                else
                {
                    if (!File.Exists(live)) continue;
                    Directory.CreateDirectory(Path.GetDirectoryName(off));
                    // Von einer anderen aktiven Mod mitbenutzt: Kopie wegräumen, Original bleibt für die andere
                    if (UsedByOther(r, rel, all)) File.Copy(live, off, true);
                    else File.Move(live, off, true);
                }
            }
            if (enabled) LoaderSetup.TryDelete(Path.Combine(DisabledRoot, ModInstaller.SafeName(r.Key)));
            else ModLibrary.DeleteEmptyDirs(_lib.PluginsDir);
            r.Enabled = enabled;
            Save(r);
        }

        /// <summary>Dateien in die Sicherung verschieben (rückgängig machbar) und den Eintrag löschen.</summary>
        public string Remove(ModRecord r)
        {
            string target = Path.Combine(_lib.BackupDir, $"entfernt-{ModInstaller.SafeName(r.Key)}-{DateTime.Now:yyyy-MM-dd_HH-mm-ss}");
            var all = All();
            foreach (string rel in r.Files)
            {
                string src = r.Enabled ? LivePath(rel) : DisabledPath(r, rel);
                if (!File.Exists(src)) continue;
                string dst = Path.Combine(target, rel.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(dst));
                if (r.Enabled && UsedByOther(r, rel, all)) File.Copy(src, dst, true);
                else File.Move(src, dst, true);
            }
            File.WriteAllText(Path.Combine(Directory.CreateDirectory(target).FullName, "mod.json"),
                JsonSerializer.Serialize(r, new JsonSerializerOptions { WriteIndented = true }));
            LoaderSetup.TryDelete(Path.Combine(DisabledRoot, ModInstaller.SafeName(r.Key)));
            Delete(r);
            ModLibrary.DeleteEmptyDirs(_lib.PluginsDir);
            ModLibrary.DeleteEmptyDirs(_lib.PatchersDir);
            return target;
        }

        /// <summary>Oberste Ordner unter plugins\, die zu dieser Mod gehören (für Anzeige und "Ordner öffnen").</summary>
        public static List<string> TopFolders(ModRecord r) =>
            r.Files.Select(f => f.Split('/')).Where(p => p.Length >= 3 && p[0] == "plugins").Select(p => p[1])
                   .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        public string Describe(ModRecord r)
        {
            var dlls = r.Files.Where(f => f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)).Select(f => f.Split('/').Last()).ToList();
            var tops = TopFolders(r);
            if (dlls.Count > 0) return string.Join(", ", dlls.Take(4)) + (dlls.Count > 4 ? " ..." : "");
            // Reines Inhalts-Paket (Texturen, Karten-Sets ...): sagen, für wen es ist
            string owner = tops.FirstOrDefault(t => All().Any(o => o.Key != r.Key && o.Files.Any(f => f.StartsWith("plugins/" + t + "/", StringComparison.OrdinalIgnoreCase) && f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))))
                           ?? tops.FirstOrDefault();
            return $"Inhalts-Paket ohne eigenen Code ({r.Files.Count} Dateien" + (owner != null ? $", liegt in plugins\\{owner}" : "") + ")";
        }
    }
}
