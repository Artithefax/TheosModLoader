using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace ShopLoader.Manager.Core
{
    public sealed class InstallResult
    {
        public ModKind Kind { get; init; }
        public string Name { get; init; }
        public string Directory { get; init; }
    }

    /// <summary>Herkunftsangaben, die beim Installieren in .manager.json landen.</summary>
    public sealed class InstallSource
    {
        public string DisplayName { get; init; }
        public string Version { get; init; }
        public string NexusGame { get; init; }
        public int? NexusModId { get; init; }
        public int? NexusFileId { get; init; }
        public string Source { get; init; }
        public string GitHubRepo { get; init; }
        public string GitHubTag { get; init; }
        public string Collection { get; init; }
        public string CollectionName { get; init; }
        /// <summary>Name und Kategorie der Nexus-Datei (z. B. "Base Set Holo", OPTIONAL).</summary>
        public string NexusFileName { get; init; }
        public string NexusFileCategory { get; init; }
    }

    /// <summary>
    /// Erkennt, was in einem Mod-Archiv steckt, und installiert es an die richtige Stelle:
    ///  - ShopLoader-Mod (mod.json)            -> Mods\&lt;id&gt;
    ///  - BepInEx-Mod (BepInEx\..., plugins\..., oder DLLs, die BepInEx benutzen) -> BepInEx\plugins\&lt;Name&gt;
    ///  - MelonLoader-Mods werden abgelehnt.
    /// </summary>
    public sealed class ModInstaller
    {
        private readonly string _game;
        private readonly ModLibrary _lib;
        private readonly LoaderSetup _setup;

        public ModInstaller(string gamePath)
        {
            _game = gamePath;
            _lib = new ModLibrary(gamePath);
            _setup = new LoaderSetup(gamePath);
        }

        public async Task<List<InstallResult>> Install(string path, InstallSource source, IProgress<string> log, CancellationToken ct = default)
        {
            _setup.EnsureGameClosed();
            string work = Path.Combine(Path.GetTempPath(), "ShopLoaderManager", "install-" + Guid.NewGuid().ToString("N"));
            try
            {
                string root;
                if (string.Equals(Path.GetExtension(path), ".dll", StringComparison.OrdinalIgnoreCase))
                {
                    root = work;
                    System.IO.Directory.CreateDirectory(root);
                    File.Copy(path, Path.Combine(root, Path.GetFileName(path)));
                }
                else if (ArchiveTools.IsArchive(path))
                {
                    log.Report("Entpacke " + Path.GetFileName(path) + " ...");
                    ArchiveTools.Extract(path, work);
                    root = work;
                }
                else if (System.IO.Directory.Exists(path))
                {
                    root = path;
                }
                else
                {
                    throw new InvalidOperationException("Dateityp wird nicht unterstützt: " + Path.GetFileName(path) + " (erlaubt: .zip, .7z, .rar, .dll)");
                }

                string rawRoot = root;
                // Hat das Archiv genau einen Ordner auf oberster Ebene, ist der die eigentliche Wurzel
                string unwrapped = Unwrap(root);
                if (unwrapped != root && source?.DisplayName == null)
                    source = new InstallSource { DisplayName = Path.GetFileName(unwrapped), Source = source?.Source ?? Path.GetFileName(path) };
                root = unwrapped;

                var manifests = System.IO.Directory.GetFiles(root, "mod.json", SearchOption.AllDirectories)
                    .Where(p => Depth(root, p) <= 4).ToList();
                if (manifests.Count > 0)
                {
                    if (_setup.LoaderNeedsUpdate) await _setup.InstallShopLoader(log, ct);
                    return manifests.Select(m => InstallShopLoaderMod(Path.GetDirectoryName(m), source, log)).ToList();
                }

                var dlls = System.IO.Directory.GetFiles(root, "*.dll", SearchOption.AllDirectories);
                var kinds = dlls.Select(d => (dll: d, kind: Classify(d))).ToList();
                if (kinds.Any(k => k.kind == DllKind.MelonLoader))
                    throw new InvalidOperationException("Das ist ein MelonLoader-Mod. MelonLoader wird nicht unterstützt, nur TheosModLoader- und BepInEx-Mods.");

                bool hasBepInExFolder = System.IO.Directory.GetDirectories(root, "*", SearchOption.AllDirectories)
                    .Any(d => string.Equals(Path.GetFileName(d), "BepInEx", StringComparison.OrdinalIgnoreCase) ||
                              string.Equals(Path.GetFileName(d), "plugins", StringComparison.OrdinalIgnoreCase) && Depth(root, d) <= 2);
                // Reine Inhalts-Pakete (Texturen für TextureReplacer, Karten-Sets für Prefab Loader ...) haben keine DLL
                bool contentPack = dlls.Length == 0;
                if (hasBepInExFolder || kinds.Any(k => k.kind == DllKind.BepInEx) || contentPack)
                {
                    if (!_setup.BepInExInstalled)
                    {
                        log.Report("Diese Mod braucht BepInEx. Installiere BepInEx ...");
                        await _setup.InstallBepInEx(log, ct);
                    }
                    else if (_setup.LoaderNeedsUpdate)
                    {
                        // ShopLoader vor 0.4.0 startet BepInEx nicht mit
                        log.Report("TheosModLoader wird aktualisiert, damit BepInEx-Mods geladen werden ...");
                        await _setup.InstallShopLoader(log, ct);
                    }
                    if (!_setup.BepInExEnabled) _setup.SetBepInExEnabled(true);
                    return new List<InstallResult> { InstallBepInExMod(rawRoot, source, path, log) };
                }

                throw new InvalidOperationException("Unbekanntes Mod-Format: weder mod.json (TheosModLoader) noch BepInEx-Plugin gefunden.");
            }
            finally
            {
                LoaderSetup.TryDelete(work);
            }
        }

        private InstallResult InstallShopLoaderMod(string modDir, InstallSource source, IProgress<string> log)
        {
            var manifest = ModLibrary.ReadManifest(Path.Combine(modDir, "mod.json"));
            string id = manifest?.Id;
            if (string.IsNullOrWhiteSpace(id) || !Regex.IsMatch(id, "^[a-z0-9_.-]+$"))
                throw new InvalidOperationException("mod.json hat keine gültige id (nur a-z, 0-9, _ . -).");

            string target = Path.Combine(_lib.ModsDir, id);
            bool wasDisabled = File.Exists(Path.Combine(target, ".disabled"));
            var oldMeta = ModMeta.Read(target);
            source = Merge(source, oldMeta);
            Backup(target, id);
            LoaderSetup.CopyDir(modDir, target);
            if (wasDisabled) File.WriteAllText(Path.Combine(target, ".disabled"), "Vom TheosModLoader abgeschaltet");
            WriteMeta(target, source, manifest.Name ?? id, manifest.Version, oldMeta, false);
            log.Report($"TheosModLoader-Mod \"{manifest.Name ?? id}\" {manifest.Version} installiert.");
            return new InstallResult { Kind = ModKind.ShopLoader, Name = manifest.Name ?? id, Directory = target };
        }

        /// <summary>
        /// Legt eine BepInEx-Mod so ab, wie sie im Archiv liegt (Ordner unter plugins\ bleiben, wie der Autor sie
        /// benannt hat), und merkt sich jede Datei. Nur lose Dateien ohne Ordner kommen nach plugins\&lt;Modname&gt;.
        /// </summary>
        private InstallResult InstallBepInExMod(string rawRoot, InstallSource source, string originalPath, IProgress<string> log)
        {
            var store = new RecordStore(_lib);
            new LegacyMigration(_lib).Run(log);
            string name = SafeName(source?.DisplayName ?? Path.GetFileNameWithoutExtension(originalPath));
            var all = store.All();
            var old = (source?.NexusModId != null ? all.FirstOrDefault(r => r.Meta?.NexusModId == source.NexusModId) : null)
                      ?? (source?.GitHubRepo != null ? all.FirstOrDefault(r => string.Equals(r.Meta?.GitHubRepo, source.GitHubRepo, StringComparison.OrdinalIgnoreCase)) : null)
                      ?? all.FirstOrDefault(r => string.Equals(r.Key, name, StringComparison.OrdinalIgnoreCase));
            string key = old?.Key ?? UniqueKey(name, all);
            bool additive = IsAdditionalFile(source, old?.Meta);
            source = Merge(source, old?.Meta);
            bool wasDisabled = old != null && !old.Enabled;
            // Vor einem echten Update den alten Stand sichern ("Vorige Version")
            if (old != null && !additive)
            {
                try { new VersionBackups(_lib).SnapshotRecord(old); }
                catch (Exception ex) { log.Report("Hinweis: alte Version konnte nicht gesichert werden: " + ex.Message); }
            }
            if (wasDisabled) store.SetEnabled(old, true);

            string root = SmartUnwrap(rawRoot);
            var map = new List<(string Src, string Rel)>();
            string configSrc = null;
            string bepRoot = System.IO.Directory.GetDirectories(root, "BepInEx", SearchOption.AllDirectories).OrderBy(d => d.Length).FirstOrDefault();
            if (bepRoot != null)
            {
                foreach (string dir in System.IO.Directory.GetDirectories(bepRoot))
                {
                    string n = Path.GetFileName(dir);
                    switch (n.ToLowerInvariant())
                    {
                        case "core": log.Report("Hinweis: BepInEx\\core aus dem Archiv wird nicht übernommen."); break;
                        case "cache": break;
                        case "config": configSrc = dir; break;
                        case "plugins": AddPluginLevel(dir, name, map); break;
                        default: AddAsIs(dir, n, map); break;
                    }
                }
            }
            else
            {
                string pluginsSrc = Child(root, "plugins"), patchersSrc = Child(root, "patchers");
                configSrc = Child(root, "config");
                if (pluginsSrc != null || patchersSrc != null)
                {
                    if (pluginsSrc != null) AddPluginLevel(pluginsSrc, name, map);
                    if (patchersSrc != null) AddAsIs(patchersSrc, "patchers", map);
                }
                else
                {
                    AddPluginLevel(root, name, map);
                }
            }
            if (map.Count == 0) throw new InvalidOperationException("Im Archiv sind keine Dateien für BepInEx.");

            // Update/Neuinstallation: alte Dateien dieser Mod, die nicht mehr dabei sind, in die Sicherung
            string stamp = DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss");
            var newRels = new HashSet<string>(map.Select(m => m.Rel), StringComparer.OrdinalIgnoreCase);
            if (old != null && !additive)
            {
                foreach (string rel in old.Files.Where(f => !newRels.Contains(f)))
                {
                    if (store.UsedByOther(old, rel, all)) continue;
                    MoveToBackup(store.LivePath(rel), Path.Combine(_lib.BackupDir, $"bepinex-{SafeName(key)}-{stamp}"), rel);
                }
            }
            // Dateien anderer Mods (oder von Hand installierte), die überschrieben werden, sichern
            foreach (var (_, rel) in map)
            {
                string live = store.LivePath(rel);
                if (File.Exists(live) && old?.Files.Contains(rel, StringComparer.OrdinalIgnoreCase) != true)
                    CopyToBackup(live, Path.Combine(_lib.BackupDir, $"ueberschrieben-von-{SafeName(key)}-{stamp}"), rel);
            }
            foreach (var (src, rel) in map)
            {
                string live = store.LivePath(rel);
                System.IO.Directory.CreateDirectory(Path.GetDirectoryName(live));
                File.Copy(src, live, true);
            }
            if (configSrc != null)
            {
                // Vorhandene Einstellungen des Nutzers nicht überschreiben
                foreach (string file in System.IO.Directory.GetFiles(configSrc, "*", SearchOption.AllDirectories))
                {
                    string t = Path.Combine(_lib.BepInExDir, "config", Path.GetRelativePath(configSrc, file));
                    System.IO.Directory.CreateDirectory(Path.GetDirectoryName(t));
                    if (!File.Exists(t)) File.Copy(file, t);
                }
            }

            var rec = new ModRecord
            {
                Key = key,
                Enabled = true,
                Meta = BuildMeta(source, source?.DisplayName ?? name, source?.Version, old?.Meta, additive),
                Files = (additive && old != null ? old.Files : new List<string>()).Concat(newRels).ToList(),
            };
            store.Save(rec);
            if (wasDisabled) store.SetEnabled(rec, false);
            ModLibrary.DeleteEmptyDirs(_lib.PluginsDir);

            var tops = RecordStore.TopFolders(rec);
            int dllCount = rec.Files.Count(f => f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase));
            log.Report($"BepInEx-Mod \"{source?.DisplayName ?? name}\" installiert: {newRels.Count} Dateien" +
                       (tops.Count > 0 ? " in plugins\\" + string.Join(", plugins\\", tops.Take(3)) : "") +
                       (dllCount == 0 ? " (Inhalts-Paket ohne eigenen Code)" : "") + ".");
            return new InstallResult { Kind = ModKind.BepInEx, Name = source?.DisplayName ?? name, Directory = tops.Count > 0 ? Path.Combine(_lib.PluginsDir, tops[0]) : _lib.PluginsDir };
        }

        /// <summary>
        /// Inhalt einer plugins-Ebene. Ohne lose Dateien sind die Ordner selbst Plugin-Ordner und bleiben wie sie sind.
        /// Mit losen Dateien (z. B. TextureReplacer.dll + objects_textures\) gehört alles zusammen nach plugins\&lt;Modname&gt;,
        /// außer Ordnern, die eine andere Mod liest (z. B. TextureReplacer\, Phone - Overhaul\).
        /// </summary>
        private void AddPluginLevel(string dir, string modName, List<(string, string)> map)
        {
            var store = new RecordStore(_lib);
            var files = System.IO.Directory.GetFiles(dir);
            foreach (string f in files)
                map.Add((f, "plugins/" + modName + "/" + Path.GetFileName(f)));
            foreach (string sub in System.IO.Directory.GetDirectories(dir))
            {
                bool asIs = files.Length == 0 || store.IsSharedFolder(Path.GetFileName(sub), modName);
                foreach (string f in System.IO.Directory.GetFiles(sub, "*", SearchOption.AllDirectories))
                    map.Add((f, "plugins/" + (asIs ? "" : modName + "/") + RecordStore.Rel(dir, f)));
            }
        }

        private static void AddAsIs(string dir, string prefix, List<(string, string)> map)
        {
            foreach (string f in System.IO.Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
                map.Add((f, prefix + "/" + RecordStore.Rel(dir, f)));
        }

        /// <summary>
        /// Überflüssige Hüllordner im Archiv entfernen, ohne Ordner zu verlieren, die zur Mod gehören:
        /// Steigt nur hinab, wenn darin BepInEx\ oder plugins\ liegt oder der innere Ordner einen schon
        /// vorhandenen Plugin-Ordner enthält (z. B. "Paket\TextureReplacer\...").
        /// </summary>
        private string SmartUnwrap(string root)
        {
            while (true)
            {
                if (Child(root, "BepInEx") != null || Child(root, "plugins") != null || Child(root, "patchers") != null) return root;
                var files = System.IO.Directory.GetFiles(root);
                var dirs = System.IO.Directory.GetDirectories(root);
                if (files.Length != 0 || dirs.Length != 1) return root;
                string child = dirs[0];
                if (System.IO.Directory.Exists(Path.Combine(_lib.PluginsDir, Path.GetFileName(child)))) return root;
                bool wrapsBepInEx = System.IO.Directory.GetDirectories(child, "*", SearchOption.AllDirectories)
                    .Any(d => Depth(child, d) <= 3 && (string.Equals(Path.GetFileName(d), "BepInEx", StringComparison.OrdinalIgnoreCase) ||
                                                       string.Equals(Path.GetFileName(d), "plugins", StringComparison.OrdinalIgnoreCase)));
                bool wrapsKnown = System.IO.Directory.GetDirectories(child)
                    .Any(d => System.IO.Directory.Exists(Path.Combine(_lib.PluginsDir, Path.GetFileName(d))));
                if (wrapsBepInEx || (wrapsKnown && System.IO.Directory.GetFiles(child, "*.dll").Length == 0)) { root = child; continue; }
                return root;
            }
        }

        private static string UniqueKey(string name, List<ModRecord> all)
        {
            string key = name;
            for (int i = 2; all.Any(r => string.Equals(r.Key, key, StringComparison.OrdinalIgnoreCase)); i++) key = $"{name} ({i})";
            return key;
        }

        private static void MoveToBackup(string file, string backupRoot, string rel)
        {
            if (!File.Exists(file)) return;
            string dst = Path.Combine(backupRoot, rel.Replace('/', Path.DirectorySeparatorChar));
            System.IO.Directory.CreateDirectory(Path.GetDirectoryName(dst));
            File.Move(file, dst, true);
        }

        private static void CopyToBackup(string file, string backupRoot, string rel)
        {
            string dst = Path.Combine(backupRoot, rel.Replace('/', Path.DirectorySeparatorChar));
            System.IO.Directory.CreateDirectory(Path.GetDirectoryName(dst));
            File.Copy(file, dst, true);
        }

        private void Backup(string dir, string label)
        {
            if (!System.IO.Directory.Exists(dir)) return;
            string target = Path.Combine(_lib.BackupDir, $"{label}-{DateTime.Now:yyyy-MM-dd_HH-mm-ss}");
            System.IO.Directory.CreateDirectory(_lib.BackupDir);
            System.IO.Directory.Move(dir, target);
            // Nur die letzten 5 Sicherungen je Mod behalten
            foreach (var old in new DirectoryInfo(_lib.BackupDir).GetDirectories(label + "-*").OrderByDescending(d => d.Name).Skip(5))
                LoaderSetup.TryDelete(old.FullName);
        }

        /// <summary>Nexus-Angaben einer früheren Installation behalten, wenn die neue Quelle keine hat (z. B. Update aus einer Datei).</summary>
        private static InstallSource Merge(InstallSource source, ModMeta old)
        {
            if (old?.NexusModId == null || source?.NexusModId != null) return source;
            return new InstallSource
            {
                DisplayName = source?.DisplayName ?? old.Name,
                Version = source?.Version,
                NexusGame = old.NexusGame,
                NexusModId = old.NexusModId,
                NexusFileId = old.NexusFileId,
                Source = source?.Source ?? old.Source,
                GitHubRepo = source?.GitHubRepo,
                GitHubTag = source?.GitHubTag,
                Collection = source?.Collection,
                CollectionName = source?.CollectionName,
                NexusFileName = source?.NexusFileName,
                NexusFileCategory = source?.NexusFileCategory,
            };
        }

        /// <summary>
        /// Gehört die neue Datei zu einer Nexus-Mod, von der schon andere Dateien im Ordner liegen
        /// (z. B. mehrere Pakete einer Mod)? Dann wird dazugelegt statt ersetzt, damit die anderen bleiben.
        /// Ersetzt wird nur, wenn der Ordner ausschließlich diese Datei (oder eine ältere Version davon) enthält.
        /// </summary>
        private static bool IsAdditionalFile(InstallSource source, ModMeta old)
        {
            if (source?.NexusModId == null || source.NexusFileId == null || old?.NexusModId != source.NexusModId) return false;
            var others = old.AllFiles().FindAll(f => !SameFile(f, source));
            return others.Count > 0;
        }

        /// <summary>Dieselbe Datei oder eine andere Version davon (gleicher Name auf Nexus). Unbenannte alte Einträge zählen als
        /// dieselbe, außer die neue Datei ist optional/zusätzlich oder kommt aus einer Kollektion, zu der die Mod schon gehört.</summary>
        private static bool SameFile(NexusFileRef f, InstallSource source)
        {
            if (f.FileId == source.NexusFileId) return true;
            if (f.Name != null && source.NexusFileName != null)
                return string.Equals(f.Name, source.NexusFileName, StringComparison.OrdinalIgnoreCase);
            string cat = (source.NexusFileCategory ?? "").ToUpperInvariant();
            bool extra = cat == "OPTIONAL" || cat == "MISCELLANEOUS" || source.Collection != null;
            return !extra;
        }

        private static void WriteMeta(string dir, InstallSource source, string name, string version, ModMeta old, bool additive) =>
            BuildMeta(source, name, version, old, additive).Write(dir);

        private static ModMeta BuildMeta(InstallSource source, string name, string version, ModMeta old, bool additive)
        {
            var meta = new ModMeta
            {
                Name = name,
                Version = version ?? source?.Version,
                NexusGame = source?.NexusGame,
                NexusModId = source?.NexusModId,
                NexusFileId = source?.NexusFileId,
                Source = source?.Source,
                GitHubRepo = source?.GitHubRepo,
                GitHubTag = source?.GitHubTag,
                Collections = old?.AllCollections(),
                Files = additive ? old?.AllFiles() : null,
                InstalledAt = DateTime.Now,
            };
            if (source?.NexusFileId != null)
            {
                meta.Files ??= new List<NexusFileRef>();
                meta.Files.RemoveAll(f => SameFile(f, source));
                meta.Files.Add(new NexusFileRef { FileId = source.NexusFileId.Value, Name = source.NexusFileName, Version = source.Version });
            }
            // Kollektionen sammeln: frühere bleiben, die aktuelle kommt dazu
            meta.AddCollection(source?.Collection, source?.CollectionName, source?.NexusGame);
            return meta;
        }

        private static string Unwrap(string root)
        {
            while (true)
            {
                var files = System.IO.Directory.GetFiles(root);
                var dirs = System.IO.Directory.GetDirectories(root);
                if (files.Length != 0 || dirs.Length != 1) return root;
                string name = Path.GetFileName(dirs[0]);
                if (name.Equals("BepInEx", StringComparison.OrdinalIgnoreCase) || name.Equals("plugins", StringComparison.OrdinalIgnoreCase)) return root;
                root = dirs[0];
            }
        }

        private static string Child(string dir, string name) =>
            System.IO.Directory.GetDirectories(dir).FirstOrDefault(d => string.Equals(Path.GetFileName(d), name, StringComparison.OrdinalIgnoreCase));

        private static int Depth(string root, string path) =>
            Path.GetRelativePath(root, path).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Length;

        public static string SafeName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) name = "Mod";
            foreach (char c in "<>:\"/\\|?*") name = name.Replace(c, '_');
            foreach (char c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
            name = Regex.Replace(name, @"[\s]+", " ").Trim().TrimEnd('.');
            return name.Length > 60 ? name.Substring(0, 60).Trim() : name;
        }

        private enum DllKind { Other, BepInEx, MelonLoader }

        /// <summary>Schaut in die Referenzen einer DLL, ohne sie zu laden.</summary>
        private static DllKind Classify(string dll)
        {
            try
            {
                using var fs = File.OpenRead(dll);
                using var pe = new PEReader(fs);
                if (!pe.HasMetadata) return DllKind.Other;
                var md = pe.GetMetadataReader();
                foreach (var h in md.AssemblyReferences)
                {
                    string n = md.GetString(md.GetAssemblyReference(h).Name);
                    if (n.StartsWith("BepInEx", StringComparison.OrdinalIgnoreCase)) return DllKind.BepInEx;
                    if (n.Equals("MelonLoader", StringComparison.OrdinalIgnoreCase)) return DllKind.MelonLoader;
                }
            }
            catch
            {
                // keine .NET-DLL
            }
            return DllKind.Other;
        }
    }
}
