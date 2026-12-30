using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json;

namespace ShopLoader.Core
{
    internal sealed class LoadedMod
    {
        public ModInfo Info;
        public ModManifest Manifest;
        public Mod Instance;
        public int ConsecutiveErrors;
    }

    /// <summary>Findet, sortiert und laedt Mods und ruft ihre Methoden fehlersicher auf.</summary>
    internal static class ModManager
    {
        private const int MaxConsecutiveErrors = 10;
        private static readonly ILog Log = Logger.For("ModManager");
        private static readonly List<LoadedMod> All = new List<LoadedMod>();

        public static IEnumerable<LoadedMod> Active => All.Where(m => m.Instance != null && m.Info.State == ModState.Loaded);
        public static IReadOnlyList<LoadedMod> Mods => All;

        public static void DiscoverAndLoad()
        {
            var found = Discover();
            var ordered = Sort(found);
            foreach (var mod in ordered)
            {
                if (mod.Info.State == ModState.Discovered)
                {
                    Load(mod);
                }
            }
            ShopLoaderApi.SetMods(All.Select(m => m.Info).ToList());

            int ok = All.Count(m => m.Info.State == ModState.Loaded);
            Log.Info($"{ok} von {All.Count} Mods geladen");
            foreach (var m in All.Where(m => m.Info.State == ModState.Failed))
            {
                Log.Warn($"Nicht geladen: {m.Info.Id}: {m.Info.Error}");
            }
        }

        private static List<LoadedMod> Discover()
        {
            var result = new List<LoadedMod>();
            foreach (string dir in Directory.GetDirectories(Paths.ModsDir).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
            {
                string manifestPath = Path.Combine(dir, "mod.json");
                if (!File.Exists(manifestPath))
                {
                    Log.Warn($"Ordner ohne mod.json uebersprungen: {Path.GetFileName(dir)}");
                    continue;
                }

                var info = new ModInfo { Directory = dir, Id = Path.GetFileName(dir), Name = Path.GetFileName(dir), Version = new Version(0, 0, 0) };
                var mod = new LoadedMod { Info = info };
                result.Add(mod);

                try
                {
                    var manifest = JsonConvert.DeserializeObject<ModManifest>(File.ReadAllText(manifestPath));
                    if (manifest == null || string.IsNullOrWhiteSpace(manifest.Id))
                        throw new InvalidDataException("mod.json braucht ein Feld \"id\"");

                    mod.Manifest = manifest;
                    info.Id = manifest.Id.Trim();
                    info.Name = string.IsNullOrWhiteSpace(manifest.Name) ? info.Id : manifest.Name;
                    info.Version = ParseVersion(manifest.Version);
                    info.Authors = manifest.Authors ?? new List<string>();
                    info.Description = manifest.Description;
                    info.State = File.Exists(Path.Combine(dir, ".disabled")) ? ModState.Disabled : ModState.Discovered;
                }
                catch (Exception ex)
                {
                    Fail(mod, "mod.json ungueltig: " + ex.Message);
                }
            }

            // Doppelte IDs abfangen
            foreach (var group in result.Where(m => m.Manifest != null).GroupBy(m => m.Info.Id, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
            {
                foreach (var dup in group) Fail(dup, $"Mod-ID \"{group.Key}\" kommt mehrfach vor");
            }

            All.Clear();
            All.AddRange(result);
            return result;
        }

        /// <summary>Topologische Sortierung nach dependencies und loadAfter, mit Pruefung auf Versionen und Zyklen.</summary>
        private static List<LoadedMod> Sort(List<LoadedMod> mods)
        {
            var byId = mods.Where(m => m.Info.State == ModState.Discovered)
                           .ToDictionary(m => m.Info.Id, StringComparer.OrdinalIgnoreCase);

            // Abhaengigkeiten pruefen, wiederholt, weil ein Ausfall weitere ausloesen kann
            bool changed = true;
            while (changed)
            {
                changed = false;
                foreach (var mod in byId.Values.ToList())
                {
                    string problem = CheckDependencies(mod, byId);
                    if (problem != null)
                    {
                        Fail(mod, problem);
                        byId.Remove(mod.Info.Id);
                        changed = true;
                    }
                }
            }

            var ordered = new List<LoadedMod>();
            var state = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase); // 1 = in Arbeit, 2 = fertig

            void Visit(LoadedMod mod, Stack<string> path)
            {
                if (state.TryGetValue(mod.Info.Id, out int s))
                {
                    if (s == 1) throw new InvalidOperationException("Zyklische Abhaengigkeit: " + string.Join(" -> ", path.Reverse()) + " -> " + mod.Info.Id);
                    return;
                }
                state[mod.Info.Id] = 1;
                path.Push(mod.Info.Id);
                var before = mod.Manifest.Dependencies.Keys.Concat(mod.Manifest.LoadAfter ?? new List<string>());
                foreach (string id in before)
                {
                    if (byId.TryGetValue(id, out var dep)) Visit(dep, path);
                }
                path.Pop();
                state[mod.Info.Id] = 2;
                ordered.Add(mod);
            }

            foreach (var mod in byId.Values.OrderBy(m => m.Info.Id, StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    Visit(mod, new Stack<string>());
                }
                catch (InvalidOperationException ex)
                {
                    Log.Error(ex.Message);
                    foreach (var id in state.Where(kv => kv.Value == 1).Select(kv => kv.Key).ToList())
                    {
                        Fail(byId[id], ex.Message);
                        state[id] = 2;
                    }
                }
            }
            return ordered.Where(m => m.Info.State == ModState.Discovered).ToList();
        }

        private static string CheckDependencies(LoadedMod mod, Dictionary<string, LoadedMod> available)
        {
            if (!string.IsNullOrEmpty(mod.Manifest.LoaderVersion) && ShopLoaderApi.LoaderVersion < ParseVersion(mod.Manifest.LoaderVersion))
                return $"braucht TheosModLoader {mod.Manifest.LoaderVersion} oder neuer";

            foreach (var dep in mod.Manifest.Dependencies)
            {
                if (!available.TryGetValue(dep.Key, out var other))
                    return $"Abhaengigkeit fehlt: {dep.Key}";
                if (!string.IsNullOrEmpty(dep.Value) && other.Info.Version < ParseVersion(dep.Value))
                    return $"braucht {dep.Key} {dep.Value}, gefunden {other.Info.Version}";
            }
            return null;
        }

        private static void Load(LoadedMod mod)
        {
            var info = mod.Info;
            try
            {
                string asmFile = mod.Manifest.Assembly;
                if (asmFile == null) asmFile = info.Id + ".dll";

                if (asmFile.Length == 0)
                {
                    // Reiner Inhalts-Mod ohne Code
                    info.State = ModState.Loaded;
                    Log.Info($"Geladen (ohne Code): {info}");
                    LoadContent(info);
                    return;
                }

                string asmPath = Path.Combine(info.Directory, asmFile);
                if (!File.Exists(asmPath))
                    throw new FileNotFoundException($"DLL nicht gefunden: {asmFile}");

                Assembly asm = Assembly.LoadFrom(asmPath);
                Type type = FindEntryType(asm, mod.Manifest.EntryPoint);

                var instance = (Mod)Activator.CreateInstance(type);
                instance.Context = new ModContext(info, Logger.For(info.Id), Path.Combine(Paths.ConfigDir, info.Id));
                Directory.CreateDirectory(instance.Context.ConfigDirectory);
                mod.Instance = instance;
                info.State = ModState.Loaded;

                Log.Info($"Geladen: {info}");
                LoadContent(info);
                Invoke(mod, "OnLoad", m => m.OnLoad());
            }
            catch (Exception ex)
            {
                Fail(mod, ex is ReflectionTypeLoadException rtle && rtle.LoaderExceptions.Length > 0
                    ? rtle.LoaderExceptions[0].Message
                    : ex.Message);
                Log.Error($"Fehler beim Laden von {info.Id}", ex);
            }
        }

        private static void LoadContent(ModInfo info)
        {
            try
            {
                int cards = Content.CardRegistry.Instance.LoadFromModDirectory(info);
                if (cards > 0) Log.Info($"{info.Id}: {cards} Karten aus cards/ geladen");
            }
            catch (Exception ex)
            {
                Log.Error($"{info.Id}: Inhalte nicht geladen", ex);
            }
        }

        private static Type FindEntryType(Assembly asm, string entryPoint)
        {
            if (!string.IsNullOrEmpty(entryPoint))
            {
                Type t = asm.GetType(entryPoint, false);
                if (t == null) throw new TypeLoadException($"entryPoint \"{entryPoint}\" nicht gefunden");
                if (!typeof(Mod).IsAssignableFrom(t)) throw new TypeLoadException($"{entryPoint} erbt nicht von ShopLoader.Mod");
                return t;
            }

            Type found = asm.GetTypes().FirstOrDefault(t => !t.IsAbstract && typeof(Mod).IsAssignableFrom(t));
            if (found == null) throw new TypeLoadException("Keine Klasse gefunden, die von ShopLoader.Mod erbt");
            return found;
        }

        /// <summary>Ruft eine Mod-Methode fuer alle aktiven Mods auf. Fehler eines Mods betreffen die anderen nicht.</summary>
        public static void Broadcast(string what, Action<Mod> call)
        {
            foreach (var mod in Active.ToList())
            {
                Invoke(mod, what, call);
            }
        }

        private static void Invoke(LoadedMod mod, string what, Action<Mod> call)
        {
            try
            {
                call(mod.Instance);
                mod.ConsecutiveErrors = 0;
            }
            catch (Exception ex)
            {
                mod.ConsecutiveErrors++;
                Logger.For(mod.Info.Id).Error($"Fehler in {what}", ex);
                if (mod.ConsecutiveErrors >= MaxConsecutiveErrors)
                {
                    Fail(mod, $"{MaxConsecutiveErrors} Fehler in Folge in {what}, Mod wurde angehalten");
                    Log.Error($"{mod.Info.Id} wurde nach {MaxConsecutiveErrors} Fehlern in Folge angehalten");
                }
            }
        }

        private static void Fail(LoadedMod mod, string error)
        {
            mod.Info.State = ModState.Failed;
            mod.Info.Error = error;
        }

        internal static Version ParseVersion(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return new Version(0, 0, 0);
            string core = text.Trim().TrimStart('v', 'V').Split('-', '+')[0];
            var parts = core.Split('.').Select(p => int.TryParse(p, out int n) ? n : 0).ToList();
            while (parts.Count < 3) parts.Add(0);
            return new Version(parts[0], parts[1], parts[2]);
        }
    }
}
