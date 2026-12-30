using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace ShopLoader.Manager.Core
{
    /// <summary>
    /// Bis Manager 0.2.x wurde jede BepInEx-Mod in einen eigenen Ordner plugins\&lt;Modname&gt;\ gesteckt. Dadurch landeten
    /// Ordner, die andere Mods lesen (z. B. TextureReplacer\objects_textures, Phone - Overhaul\App Images,
    /// Real TCG Overhaul, MyCurioProductsData), eine Ebene zu tief und wurden nicht gefunden.
    /// Diese Umstellung legt die Unterordner solcher Mods wieder direkt nach plugins\ (so wie im Archiv)
    /// und merkt sich jede Datei. Was verschoben wurde, steht in ShopLoader\manager\umstellung-*.log.
    /// </summary>
    public sealed class LegacyMigration
    {
        private readonly ModLibrary _lib;
        private readonly RecordStore _store;

        public LegacyMigration(ModLibrary lib) { _lib = lib; _store = new RecordStore(lib); }

        public bool Needed =>
            new[] { _lib.PluginsDir, _lib.DisabledPluginsDir }.Where(Directory.Exists)
                .SelectMany(Directory.GetDirectories).Any(d => File.Exists(Path.Combine(d, ModMeta.FileName)));

        public int Run(IProgress<string> log)
        {
            if (!Needed) return 0;
            var lines = new List<string>();
            int count = 0;
            foreach (var (root, enabled) in new[] { (_lib.PluginsDir, true), (_lib.DisabledPluginsDir, false) })
            {
                if (!Directory.Exists(root)) continue;
                // Echte Plugin-Ordner (mit eigenen Dateien) zuerst, Hüllordner danach
                var dirs = Directory.GetDirectories(root)
                    .OrderBy(d => Directory.GetFiles(d).Any(f => !f.EndsWith(ModMeta.FileName, StringComparison.OrdinalIgnoreCase)) ? 0 : 1)
                    .ThenBy(d => d, StringComparer.OrdinalIgnoreCase).ToList();
                foreach (string dir in dirs)
                {
                    var meta = ModMeta.Read(dir);
                    if (meta == null) continue;
                    try
                    {
                        Migrate(dir, meta, enabled, lines);
                        count++;
                    }
                    catch (Exception ex)
                    {
                        lines.Add($"FEHLER bei {dir}: {ex.Message}");
                        log?.Report($"Umstellung von \"{Path.GetFileName(dir)}\" fehlgeschlagen: {ex.Message}");
                    }
                }
            }
            ModLibrary.DeleteEmptyDirs(_lib.PluginsDir);
            ModLibrary.DeleteEmptyDirs(_lib.PatchersDir);
            if (Directory.Exists(_lib.DisabledPluginsDir)) ModLibrary.DeleteEmptyDirs(_lib.DisabledPluginsDir);
            Directory.CreateDirectory(_lib.ManagerDir);
            File.WriteAllLines(Path.Combine(_lib.ManagerDir, $"umstellung-{DateTime.Now:yyyy-MM-dd_HH-mm-ss}.log"), lines);
            log?.Report($"{count} BepInEx-Mods auf die neue Ablage umgestellt (Ordner liegen jetzt so, wie die Mods sie erwarten).");
            return count;
        }

        private void Migrate(string dir, ModMeta meta, bool enabled, List<string> lines)
        {
            string folder = Path.GetFileName(dir);
            var all = _store.All();
            string key = ModInstaller.SafeName(meta.Name ?? folder);
            for (int i = 2; all.Any(r => string.Equals(r.Key, key, StringComparison.OrdinalIgnoreCase)); i++) key = $"{ModInstaller.SafeName(meta.Name ?? folder)} ({i})";
            var rec = new ModRecord { Key = key, Enabled = enabled, Meta = meta };

            // plugins\<Mod>\<Unterordner>\... -> plugins\<Unterordner>\...;  plugins\<Mod>\datei -> bleibt
            // Hat der Ordner eigene Dateien (z. B. TextureReplacer.dll), ist er selbst der Plugin-Ordner:
            // dann bleiben seine Unterordner, außer sie sind Ordner, die eine andere Mod liest.
            var moves = new List<(string Src, string Rel)>();
            var own = Directory.GetFiles(dir).Where(f => !string.Equals(Path.GetFileName(f), ModMeta.FileName, StringComparison.OrdinalIgnoreCase)).ToList();
            foreach (string f in own)
                moves.Add((f, "plugins/" + folder + "/" + Path.GetFileName(f)));
            foreach (string sub in Directory.GetDirectories(dir))
            {
                bool unwrap = own.Count == 0 || _store.IsSharedFolder(Path.GetFileName(sub), folder);
                foreach (string f in Directory.GetFiles(sub, "*", SearchOption.AllDirectories))
                    moves.Add((f, "plugins/" + (unwrap ? "" : folder + "/") + RecordStore.Rel(dir, f)));
            }
            // Patcher lagen in patchers\<Mod>\...
            string patcher = Path.Combine(_lib.PatchersDir, folder);
            if (Directory.Exists(patcher))
            {
                foreach (string f in Directory.GetFiles(patcher))
                    moves.Add((f, "patchers/" + folder + "/" + Path.GetFileName(f)));
                foreach (string sub in Directory.GetDirectories(patcher))
                    foreach (string f in Directory.GetFiles(sub, "*", SearchOption.AllDirectories))
                        moves.Add((f, "patchers/" + RecordStore.Rel(patcher, f)));
            }

            foreach (var (src, rel) in moves)
            {
                string dst = enabled ? _store.LivePath(rel) : _store.DisabledPath(rec, rel);
                if (!string.Equals(Path.GetFullPath(src), Path.GetFullPath(dst), StringComparison.OrdinalIgnoreCase))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(dst));
                    File.Move(src, dst, true);
                    lines.Add($"{src} -> {dst}");
                }
                rec.Files.Add(rel);
            }
            File.Delete(Path.Combine(dir, ModMeta.FileName));
            _store.Save(rec);
            lines.Add($"Mod \"{key}\": {rec.Files.Count} Dateien" + (enabled ? "" : " (ausgeschaltet)"));
        }
    }
}
