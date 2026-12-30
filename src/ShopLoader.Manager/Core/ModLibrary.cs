using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ShopLoader.Manager.Core
{
    public enum ModKind { ShopLoader, BepInEx }

    /// <summary>Eine installierte Datei einer Nexus-Mod.</summary>
    public sealed class NexusFileRef
    {
        [JsonPropertyName("fileId")] public int FileId { get; set; }
        [JsonPropertyName("name")] public string Name { get; set; }
        [JsonPropertyName("version")] public string Version { get; set; }
    }

    /// <summary>Verweis auf eine Nexus-Kollektion.</summary>
    public sealed class CollectionRef
    {
        [JsonPropertyName("slug")] public string Slug { get; set; }
        [JsonPropertyName("name")] public string Name { get; set; }
        [JsonPropertyName("game")] public string Game { get; set; }
        [JsonIgnore] public string DisplayName => string.IsNullOrWhiteSpace(Name) ? Slug : Name;
    }

    /// <summary>Herkunft einer Mod, liegt als .manager.json im Mod-Ordner.</summary>
    public sealed class ModMeta
    {
        public const string FileName = ".manager.json";

        [JsonPropertyName("name")] public string Name { get; set; }
        [JsonPropertyName("version")] public string Version { get; set; }
        [JsonPropertyName("nexusGame")] public string NexusGame { get; set; }
        [JsonPropertyName("nexusModId")] public int? NexusModId { get; set; }
        [JsonPropertyName("nexusFileId")] public int? NexusFileId { get; set; }
        [JsonPropertyName("source")] public string Source { get; set; }
        /// <summary>"Besitzer/Repo" und Release-Tag, wenn die Mod über den Katalog aus einem GitHub-Release kam.</summary>
        [JsonPropertyName("githubRepo")] public string GitHubRepo { get; set; }
        [JsonPropertyName("githubTag")] public string GitHubTag { get; set; }
        /// <summary>Alte Einzelangabe (Manager 0.2.0), wird beim Lesen in Collections übernommen.</summary>
        [JsonPropertyName("collection")] public string Collection { get; set; }
        /// <summary>Alle Nexus-Kollektionen, über die diese Mod installiert oder erkannt wurde.</summary>
        [JsonPropertyName("collections")] public List<CollectionRef> Collections { get; set; }
        /// <summary>Alle Nexus-Dateien dieser Mod, die im Ordner liegen (eine Mod kann mehrere Pakete haben).</summary>
        [JsonPropertyName("files")] public List<NexusFileRef> Files { get; set; }
        [JsonPropertyName("installedAt")] public DateTime InstalledAt { get; set; }

        /// <summary>Installierte Dateien; ältere Einträge ohne Liste liefern die Einzelangabe.</summary>
        public List<NexusFileRef> AllFiles()
        {
            var list = new List<NexusFileRef>(Files ?? new List<NexusFileRef>());
            if (NexusFileId != null && !list.Exists(f => f.FileId == NexusFileId)) list.Add(new NexusFileRef { FileId = NexusFileId.Value, Version = Version });
            return list;
        }

        /// <summary>Kollektionen inklusive der alten Einzelangabe, ohne Doppelte.</summary>
        public List<CollectionRef> AllCollections()
        {
            var list = new List<CollectionRef>();
            foreach (var c in Collections ?? new List<CollectionRef>())
                if (!string.IsNullOrEmpty(c?.Slug) && !list.Exists(x => x.Slug == c.Slug)) list.Add(c);
            if (!string.IsNullOrEmpty(Collection) && !list.Exists(x => x.Slug == Collection))
                list.Add(new CollectionRef { Slug = Collection });
            return list;
        }

        /// <summary>Kollektion vermerken. Liefert true, wenn sich etwas geändert hat (neu oder Name ergänzt).</summary>
        public bool AddCollection(string slug, string name, string game)
        {
            if (string.IsNullOrEmpty(slug)) return false;
            bool migrated = Collection != null;
            var list = AllCollections();
            var existing = list.Find(x => x.Slug == slug);
            bool changed;
            if (existing == null) { list.Add(new CollectionRef { Slug = slug, Name = name, Game = game }); changed = true; }
            else
            {
                changed = (!string.IsNullOrEmpty(name) && existing.Name != name) || (existing.Game == null && game != null);
                if (!string.IsNullOrEmpty(name)) existing.Name = name;
                existing.Game ??= game;
            }
            Collections = list;
            Collection = null;
            return changed || migrated;
        }

        public static ModMeta Read(string dir)
        {
            try
            {
                string p = Path.Combine(dir, FileName);
                return File.Exists(p) ? JsonSerializer.Deserialize<ModMeta>(File.ReadAllText(p)) : null;
            }
            catch
            {
                return null;
            }
        }

        public void Write(string dir) =>
            File.WriteAllText(Path.Combine(dir, FileName), JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
    }

    /// <summary>Eine installierte Mod, wie der Manager sie sieht.</summary>
    public sealed class InstalledMod
    {
        public ModKind Kind { get; init; }
        public string Id { get; init; }
        public string Name { get; init; }
        public string Version { get; init; }
        public string Authors { get; init; }
        public string Description { get; init; }
        public string Directory { get; init; }
        public bool Enabled { get; init; }
        public ModMeta Meta { get; init; }
        /// <summary>Gesetzt bei BepInEx-Mods, die der Manager dateigenau installiert hat.</summary>
        public ModRecord Record { get; init; }

        public string KindLabel => Kind == ModKind.ShopLoader ? "TheosModLoader" : "BepInEx";

        /// <summary>Fester Schlüssel einer Mod (für Profile, Fehlersuche, "Alle aus").</summary>
        public string Key => Record != null ? "R:" + Record.Key : (Kind == ModKind.ShopLoader ? "S:" + Id : "B:" + Path.GetFileName(Directory));

        /// <summary>DLLs dieser Mod (aktiv oder im Ausgeschaltet-Speicher).</summary>
        public List<string> Dlls(ModLibrary lib)
        {
            try
            {
                if (Record != null)
                {
                    var store = new RecordStore(lib);
                    return Record.Files.Where(f => f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                        .Select(f => Record.Enabled ? store.LivePath(f) : store.DisabledPath(Record, f)).Where(File.Exists).ToList();
                }
                if (File.Exists(Directory)) return Directory.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ? new List<string> { Directory } : new List<string>();
                if (System.IO.Directory.Exists(Directory)) return System.IO.Directory.GetFiles(Directory, "*.dll", SearchOption.AllDirectories).ToList();
            }
            catch { }
            return new List<string>();
        }
        public string NexusUrl => Meta?.NexusModId != null ? $"https://www.nexusmods.com/{Meta.NexusGame ?? Game.NexusDomain}/mods/{Meta.NexusModId}" : null;
    }

    /// <summary>Liest und verändert die Mods im Spielordner.</summary>
    public sealed class ModLibrary
    {
        private readonly string _game;

        public ModLibrary(string gamePath) { _game = gamePath; }

        public string GameDir => _game;
        public string ModsDir => Path.Combine(_game, "Mods");
        public string BepInExDir => Path.Combine(_game, "BepInEx");
        public string PluginsDir => Path.Combine(BepInExDir, "plugins");
        public string PatchersDir => Path.Combine(BepInExDir, "patchers");
        public string DisabledPluginsDir => Path.Combine(BepInExDir, "plugins_disabled");
        public string ManagerDir => Path.Combine(_game, "ShopLoader", "manager");
        public string BackupDir => Path.Combine(ManagerDir, "backups");

        public List<InstalledMod> Scan()
        {
            var result = new List<InstalledMod>();
            if (System.IO.Directory.Exists(ModsDir))
            {
                foreach (string dir in System.IO.Directory.GetDirectories(ModsDir))
                {
                    var manifest = ReadManifest(Path.Combine(dir, "mod.json"));
                    if (manifest == null) continue;
                    result.Add(new InstalledMod
                    {
                        Kind = ModKind.ShopLoader,
                        Id = manifest.Id ?? Path.GetFileName(dir),
                        Name = manifest.Name ?? manifest.Id ?? Path.GetFileName(dir),
                        Version = manifest.Version,
                        Authors = manifest.Authors != null ? string.Join(", ", manifest.Authors) : null,
                        Description = manifest.Description,
                        Directory = dir,
                        Enabled = !File.Exists(Path.Combine(dir, ".disabled")),
                        Meta = ModMeta.Read(dir),
                    });
                }
            }
            var store = new RecordStore(this);
            var records = store.All();
            foreach (var r in records)
            {
                var tops = RecordStore.TopFolders(r);
                result.Add(new InstalledMod
                {
                    Kind = ModKind.BepInEx,
                    Id = r.Key,
                    Name = r.Meta?.Name ?? r.Key,
                    Version = r.Meta?.Version,
                    Directory = tops.Count > 0 ? Path.Combine(PluginsDir, tops[0]) : PluginsDir,
                    Enabled = r.Enabled,
                    Meta = r.Meta,
                    Record = r,
                    Description = store.Describe(r),
                });
            }
            // Ordner, die keiner verwalteten Mod gehören (von Hand installiert oder ältere Manager-Version)
            var owned = new HashSet<string>(records.SelectMany(RecordStore.TopFolders), StringComparer.OrdinalIgnoreCase);
            AddBepInEx(result, PluginsDir, true, owned);
            AddBepInEx(result, DisabledPluginsDir, false, null);
            return result.OrderBy(m => m.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        private static void AddBepInEx(List<InstalledMod> result, string root, bool enabled, HashSet<string> owned)
        {
            if (!System.IO.Directory.Exists(root)) return;
            foreach (string dir in System.IO.Directory.GetDirectories(root))
            {
                if (owned != null && owned.Contains(Path.GetFileName(dir))) continue;
                var meta = ModMeta.Read(dir);
                result.Add(new InstalledMod
                {
                    Kind = ModKind.BepInEx,
                    Id = Path.GetFileName(dir),
                    Name = meta?.Name ?? Path.GetFileName(dir),
                    Version = meta?.Version,
                    Directory = dir,
                    Enabled = enabled,
                    Meta = meta,
                    Description = DescribeDlls(dir),
                });
            }
            // Lose DLLs direkt in plugins\ (von Hand installiert)
            foreach (string dll in System.IO.Directory.GetFiles(root, "*.dll"))
            {
                if (owned != null && owned.Contains(Path.GetFileName(dll))) continue;
                result.Add(new InstalledMod
                {
                    Kind = ModKind.BepInEx,
                    Id = Path.GetFileName(dll),
                    Name = Path.GetFileNameWithoutExtension(dll),
                    Directory = dll,
                    Enabled = enabled,
                    Description = "Einzelne DLL in " + Path.GetFileName(root),
                });
            }
        }

        private static string DescribeDlls(string dir)
        {
            try
            {
                var dlls = System.IO.Directory.GetFiles(dir, "*.dll", SearchOption.AllDirectories).Select(Path.GetFileName).ToList();
                return dlls.Count == 0 ? "Keine DLL gefunden" : string.Join(", ", dlls.Take(4)) + (dlls.Count > 4 ? " ..." : "");
            }
            catch
            {
                return null;
            }
        }

        /// <summary>Vermerkt bei einer installierten Mod, dass sie zu einer Kollektion gehört. Lose DLLs ohne eigenen Ordner gehen nicht.</summary>
        public bool TagCollection(InstalledMod mod, string slug, string name, string game)
        {
            if (mod.Record != null)
            {
                mod.Record.Meta ??= new ModMeta { Name = mod.Name, InstalledAt = DateTime.Now };
                if (!mod.Record.Meta.AddCollection(slug, name, game)) return false;
                new RecordStore(this).Save(mod.Record);
                return true;
            }
            if (!System.IO.Directory.Exists(mod.Directory)) return false;
            var meta = ModMeta.Read(mod.Directory) ?? new ModMeta { Name = mod.Name, Version = mod.Version, InstalledAt = DateTime.Now };
            if (!meta.AddCollection(slug, name, game)) return false;
            meta.Write(mod.Directory);
            return true;
        }

        public void SetEnabled(InstalledMod mod, bool enabled)
        {
            if (mod.Record != null) { new RecordStore(this).SetEnabled(mod.Record, enabled); return; }
            if (mod.Kind == ModKind.ShopLoader)
            {
                string flag = Path.Combine(mod.Directory, ".disabled");
                if (enabled && File.Exists(flag)) File.Delete(flag);
                if (!enabled && !File.Exists(flag)) File.WriteAllText(flag, "Vom TheosModLoader abgeschaltet");
                return;
            }
            string targetRoot = enabled ? PluginsDir : DisabledPluginsDir;
            System.IO.Directory.CreateDirectory(targetRoot);
            string target = Path.Combine(targetRoot, Path.GetFileName(mod.Directory));
            if (string.Equals(Path.GetFullPath(target), Path.GetFullPath(mod.Directory), StringComparison.OrdinalIgnoreCase)) return;
            if (File.Exists(mod.Directory)) File.Move(mod.Directory, target, true);
            else System.IO.Directory.Move(mod.Directory, target);
        }

        /// <summary>Entfernt eine Mod, indem sie in die Sicherung verschoben wird (rückgängig machbar). Liefert den Sicherungsort.</summary>
        public string Remove(InstalledMod mod)
        {
            if (mod.Record != null) return new RecordStore(this).Remove(mod.Record);
            string target = Path.Combine(BackupDir, $"entfernt-{ModInstaller.SafeName(Path.GetFileName(mod.Directory))}-{DateTime.Now:yyyy-MM-dd_HH-mm-ss}");
            System.IO.Directory.CreateDirectory(target);
            if (File.Exists(mod.Directory)) File.Move(mod.Directory, Path.Combine(target, Path.GetFileName(mod.Directory)));
            else if (System.IO.Directory.Exists(mod.Directory)) System.IO.Directory.Move(mod.Directory, Path.Combine(target, Path.GetFileName(mod.Directory)));
            if (mod.Kind == ModKind.BepInEx)
            {
                string patcher = Path.Combine(PatchersDir, Path.GetFileName(mod.Directory));
                if (System.IO.Directory.Exists(patcher)) System.IO.Directory.Move(patcher, Path.Combine(target, "patchers"));
            }
            return target;
        }

        /// <summary>Leere Ordner unterhalb von root entfernen (root selbst bleibt).</summary>
        public static void DeleteEmptyDirs(string root)
        {
            if (!System.IO.Directory.Exists(root)) return;
            foreach (string d in System.IO.Directory.GetDirectories(root))
            {
                DeleteEmptyDirs(d);
                try { if (!System.IO.Directory.EnumerateFileSystemEntries(d).Any()) System.IO.Directory.Delete(d); } catch { }
            }
        }

        public static ShopLoaderManifest ReadManifest(string path)
        {
            try
            {
                return File.Exists(path)
                    ? JsonSerializer.Deserialize<ShopLoaderManifest>(File.ReadAllText(path), new JsonSerializerOptions { ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true })
                    : null;
            }
            catch
            {
                return null;
            }
        }
    }

    public sealed class ShopLoaderManifest
    {
        [JsonPropertyName("id")] public string Id { get; set; }
        [JsonPropertyName("name")] public string Name { get; set; }
        [JsonPropertyName("version")] public string Version { get; set; }
        [JsonPropertyName("authors")] public List<string> Authors { get; set; }
        [JsonPropertyName("description")] public string Description { get; set; }
        [JsonPropertyName("nexusId")] public int? NexusId { get; set; }
    }
}
