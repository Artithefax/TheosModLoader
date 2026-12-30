using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace ShopLoader.Manager.Core
{
    public enum ModHealth { Unknown, Off, NotStartedYet, Ok, Content, Warning, Error, NotLoaded }

    /// <summary>Ergebnis der Diagnose für eine Mod.</summary>
    public sealed class ModDiagnosis
    {
        public ModHealth Health { get; set; } = ModHealth.Unknown;
        public string Summary { get; set; } = "";
        public List<string> Details { get; } = new List<string>();
        public List<string> Hints { get; } = new List<string>();
        public List<PluginInfo> Plugins { get; } = new List<PluginInfo>();
    }

    /// <summary>
    /// Liest nach dem Spielen BepInEx\LogOutput.log und ShopLoader\logs\latest.log und ordnet Meldungen den Mods zu.
    /// Prüft außerdem Abhängigkeiten (BepInDependency), doppelte Plugins und Inhalts-Pakete ohne passende Grund-Mod.
    /// </summary>
    public sealed class Diagnostics
    {
        private static readonly Regex LineRx = new Regex(@"^\[(?<lvl>Debug|Info|Message|Warning|Error|Fatal)\s*:\s*(?<src>[^\]]*?)\s*\]\s?(?<msg>.*)$", RegexOptions.Compiled);
        private static readonly Regex LoadingRx = new Regex(@"^Loading \[(?<name>.+) (?<ver>[^ \]]+)\]$", RegexOptions.Compiled);
        private static readonly Regex SkipRx = new Regex(@"^Skipping \[(?<name>.+) (?<ver>[^ \]]+)\] because (?<why>.+)$", RegexOptions.Compiled);
        private static readonly Regex CouldNotRx = new Regex(@"^Could not load \[(?<name>.+?)(?: (?<ver>[^ \]]+))?\] because (?<why>.+)$", RegexOptions.Compiled);
        private static readonly Regex ErrLoadRx = new Regex(@"^Error loading \[(?<name>.+?)(?: (?<ver>[^ \]]+))?\]\s*:?\s*(?<why>.*)$", RegexOptions.Compiled);

        /// <summary>Ordner unter plugins\, die von einer bestimmten Mod gelesen werden (Name der DLL, die vorhanden sein muss).</summary>
        private static readonly (string Folder, string Dll, string Label)[] Hosts =
        {
            ("TextureReplacer", "TextureReplacer.dll", "TextureReplacer"),
        };

        public DateTime? BepLogTime { get; private set; }
        public DateTime? ShopLogTime { get; private set; }
        public List<string> GlobalHints { get; } = new List<string>();
        public Dictionary<string, ModDiagnosis> ByKey { get; } = new Dictionary<string, ModDiagnosis>();

        private sealed class LogMsg { public string Level, Source, Text; }

        public static Diagnostics Run(string game, List<InstalledMod> mods)
        {
            var d = new Diagnostics();
            d.Analyze(game, mods);
            return d;
        }

        private void Analyze(string game, List<InstalledMod> mods)
        {
            var lib = new ModLibrary(game);
            foreach (var m in mods)
            {
                var md = new ModDiagnosis();
                if (m.Kind == ModKind.BepInEx)
                    foreach (string dll in m.Dlls(lib)) md.Plugins.AddRange(PluginScanner.Scan(dll));
                ByKey[m.Key] = md;
            }

            // ---- Log lesen
            string bepLog = Path.Combine(game, "BepInEx", "LogOutput.log");
            var msgs = new List<LogMsg>();
            var loaded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var notLoaded = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (File.Exists(bepLog))
            {
                BepLogTime = File.GetLastWriteTime(bepLog);
                foreach (var msg in ReadLog(bepLog))
                {
                    msgs.Add(msg);
                    if (!msg.Source.Equals("BepInEx", StringComparison.OrdinalIgnoreCase)) continue;
                    Match x;
                    if ((x = LoadingRx.Match(msg.Text)).Success) { loaded.Add(x.Groups["name"].Value); loaded.Add(x.Groups["name"].Value + " " + x.Groups["ver"].Value); }
                    else if ((x = SkipRx.Match(msg.Text)).Success) notLoaded[x.Groups["name"].Value + " " + x.Groups["ver"].Value] = Translate(x.Groups["why"].Value);
                    else if ((x = CouldNotRx.Match(msg.Text)).Success) notLoaded[x.Groups["name"].Value] = Translate(x.Groups["why"].Value);
                    else if ((x = ErrLoadRx.Match(msg.Text)).Success) notLoaded[x.Groups["name"].Value] = "Fehler beim Laden: " + x.Groups["why"].Value;
                }
            }
            var problems = msgs.Where(m => m.Level is "Error" or "Fatal").ToList();
            string bepPrefix = Path.Combine(game, "BepInEx") + "\\";
            foreach (var e in problems) e.Text = e.Text.Replace(bepPrefix, "", StringComparison.OrdinalIgnoreCase);

            // Ordner jeder Mod; Fehler, die einen Pfad nennen, gehören der Mod, in deren Ordner er liegt (nicht der Mod, die meldet)
            var dirsOf = new Dictionary<string, List<string>>();
            foreach (var m in mods)
                dirsOf[m.Key] = m.Kind != ModKind.BepInEx ? new List<string>()
                    : m.Record != null
                        ? m.Record.Files.Where(f => f.Contains('/')).Select(f => f.Substring(0, f.LastIndexOf('/')).Replace('/', '\\')).Distinct(StringComparer.OrdinalIgnoreCase).Select(x => x + "\\").ToList()
                        : new List<string> { "plugins\\" + Path.GetFileName(m.Directory) + "\\" };
            var ownersByPath = problems.ToDictionary(e => e, e => mods.Where(m => m.Enabled && dirsOf[m.Key].Any(dd => ContainsDir(e.Text, dd))).Select(m => m.Key).ToHashSet());

            // ShopLoader-Log
            string shopLog = Path.Combine(game, "ShopLoader", "logs", "latest.log");
            var shopLines = new List<string>();
            if (File.Exists(shopLog))
            {
                ShopLogTime = File.GetLastWriteTime(shopLog);
                try { shopLines = ReadShared(shopLog); } catch { }
            }

            // ---- Plugins aller eingeschalteten Mods (für Abhängigkeiten)
            var enabledPlugins = mods.Where(m => m.Enabled).SelectMany(m => ByKey[m.Key].Plugins.Select(p => (Mod: m, Plugin: p))).ToList();
            var byGuid = enabledPlugins.GroupBy(p => p.Plugin.Guid, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
            var disabledByGuid = mods.Where(m => !m.Enabled).SelectMany(m => ByKey[m.Key].Plugins.Select(p => (Mod: m, Plugin: p)))
                .GroupBy(p => p.Plugin.Guid, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().Mod, StringComparer.OrdinalIgnoreCase);
            var enabledDllNames = new HashSet<string>(mods.Where(m => m.Enabled).SelectMany(m => m.Dlls(lib)).Select(Path.GetFileName), StringComparer.OrdinalIgnoreCase);
            var enabledPluginNames = enabledPlugins.Select(p => (p.Plugin.Name ?? "").Replace(" ", "")).ToList();
            bool HostPresent(string dll, string label) =>
                enabledDllNames.Contains(dll) || enabledPluginNames.Any(n => n.StartsWith(label.Replace(" ", ""), StringComparison.OrdinalIgnoreCase));

            foreach (var m in mods)
            {
                var md = ByKey[m.Key];
                if (!m.Enabled) { md.Health = ModHealth.Off; md.Summary = "ausgeschaltet"; continue; }

                // Abhängigkeiten und Konflikte (unabhängig vom Log)
                foreach (var p in md.Plugins)
                {
                    foreach (string req in p.Requires)
                    {
                        if (byGuid.ContainsKey(req)) continue;
                        if (disabledByGuid.TryGetValue(req, out var off)) md.Hints.Add($"Braucht \"{off.Name}\", die ist aber ausgeschaltet.");
                        else md.Hints.Add($"Braucht eine Mod, die fehlt (Plugin-ID {req}).");
                    }
                    foreach (string inc in p.Incompatible)
                        if (byGuid.TryGetValue(inc, out var other))
                            md.Hints.Add($"Verträgt sich nicht mit \"{other[0].Mod.Name}\".");
                    if (byGuid.TryGetValue(p.Guid, out var same))
                    {
                        var others = same.Where(x => x.Mod.Key != m.Key).Select(x => x.Mod.Name).Distinct().ToList();
                        if (others.Count > 0) md.Hints.Add($"Plugin \"{p.Name}\" ist doppelt installiert, auch in: {string.Join(", ", others)}. BepInEx lädt nur eine Kopie.");
                    }
                }
                if (m.Record != null)
                {
                    foreach (var h in Hosts)
                        if (m.Record.Files.Any(f => f.StartsWith("plugins/" + h.Folder + "/", StringComparison.OrdinalIgnoreCase)) &&
                            !m.Record.Files.Any(f => f.StartsWith("plugins/" + h.Folder + "/", StringComparison.OrdinalIgnoreCase) && f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) &&
                            !HostPresent(h.Dll, h.Label))
                            md.Hints.Add($"Ist ein Paket für {h.Label}, aber {h.Label} ist nicht installiert oder ausgeschaltet.");
                    if (m.Record.Files.Any(f => f.IndexOf("_prefabloader/", StringComparison.OrdinalIgnoreCase) >= 0) && !HostPresent("EnhancedPrefabLoader.dll", "Enhanced Prefab Loader"))
                        md.Hints.Add("Enthält Inhalte für Enhanced Prefab Loader, der ist aber nicht installiert oder ausgeschaltet.");
                    // Gleiche Dateien in zwei Mods sind kein Problem: auf der Platte liegt nur eine Kopie.
                }

                // Log-Auswertung
                // Letzte Änderung durch den Manager (Installieren, Umstellen, Ein-/Ausschalten). Ein älteres Log sagt über den jetzigen Stand nichts.
                DateTime installed = m.Meta?.InstalledAt ?? DateTime.MinValue;
                if (m.Record != null)
                {
                    string rj = Path.Combine(lib.ManagerDir, "mods", ModInstaller.SafeName(m.Record.Key) + ".json");
                    if (File.Exists(rj) && File.GetLastWriteTime(rj) > installed) installed = File.GetLastWriteTime(rj);
                }
                if (m.Kind == ModKind.ShopLoader)
                {
                    if (ShopLogTime == null || installed > ShopLogTime) { md.Health = ModHealth.NotStartedYet; md.Summary = "noch nicht gespielt"; }
                    else
                    {
                        string id = m.Id;
                        var fail = shopLines.FirstOrDefault(l => l.Contains("Nicht geladen: " + id + ":"));
                        var errs = shopLines.Where(l => l.Contains("[ERROR]") && (l.Contains("[" + id + "]") || l.Contains(" " + id + ":") || l.EndsWith(" " + id))).ToList();
                        bool ok = shopLines.Any(l => l.Contains("(" + id + ")") && l.Contains("Geladen"));
                        if (fail != null) { md.Health = ModHealth.NotLoaded; md.Summary = "nicht geladen"; md.Details.Add(fail.Substring(fail.IndexOf("Nicht geladen", StringComparison.Ordinal))); }
                        else if (errs.Count > 0) { md.Health = ModHealth.Error; md.Summary = $"{errs.Count} Fehler"; md.Details.AddRange(errs.Take(5)); }
                        else if (ok) { md.Health = ModHealth.Ok; md.Summary = "läuft"; }
                        else { md.Health = ModHealth.NotLoaded; md.Summary = "nicht im Log"; }
                    }
                }
                else if (BepLogTime == null || installed > BepLogTime)
                {
                    md.Health = ModHealth.NotStartedYet; md.Summary = "noch nicht gespielt";
                }
                else
                {
                    var names = md.Plugins.Select(p => p.Name).Where(n => n != null).ToList();
                    var errs = new List<string>();
                    int harmless = 0;
                    foreach (var e in problems)
                    {
                        var byPath = ownersByPath[e];
                        bool mine = byPath.Count > 0 ? byPath.Contains(m.Key) : names.Any(n => e.Source.Equals(n, StringComparison.OrdinalIgnoreCase));
                        if (mine) errs.Add($"[{e.Source}] {FirstLine(e.Text)}");
                        if (mine && e.Text.Contains("will not be processed")) harmless++;
                        if (mine && byPath.Count == 1 && e.Text.Contains("will not be processed") && !md.Hints.Any(h => h.StartsWith("Fehler im Paket")))
                            md.Hints.Add("Fehler im Paket selbst: Der Autor hat einen Eintrag doppelt angelegt. Harmlos, der doppelte Eintrag wird übersprungen; beheben kann es nur der Autor.");
                    }
                    // Name allein reicht nicht: bei zwei Kopien wird eine geladen, die andere übersprungen (unterscheidbar an der Version)
                    string NotLoadedWhy(PluginInfo p)
                    {
                        string nv = p.Name + " " + p.Version;
                        if (notLoaded.TryGetValue(nv, out var w) && !loaded.Contains(nv)) return w;
                        if (notLoaded.TryGetValue(p.Name, out w) && !loaded.Contains(p.Name)) return w;
                        return null;
                    }
                    var nlInfo = md.Plugins.Where(p => p.Name != null).Select(p => (p.Name, Why: NotLoadedWhy(p))).Where(x => x.Why != null).ToList();
                    var nl = nlInfo.Select(x => x.Name).ToList();
                    var missing = names.Where(n => !loaded.Contains(n) && !nl.Contains(n)).ToList();
                    if (nl.Count > 0 && nl.Count == names.Count)
                    {
                        md.Health = ModHealth.NotLoaded; md.Summary = "nicht geladen";
                        foreach (var (n, why) in nlInfo) md.Details.Add($"{n}: {why}");
                    }
                    else if (names.Count > 0 && missing.Count == names.Count)
                    {
                        md.Health = ModHealth.NotLoaded; md.Summary = "nicht geladen";
                        md.Details.Add("Taucht im BepInEx-Log nicht auf.");
                    }
                    else if (errs.Count > 0 && harmless == errs.Count)
                    {
                        md.Health = ModHealth.Warning; md.Summary = "Hinweis";
                        md.Details.AddRange(errs.Distinct().Take(3));
                    }
                    else if (errs.Count > 0)
                    {
                        md.Health = ModHealth.Error; md.Summary = $"{errs.Count} Fehler";
                        md.Details.AddRange(errs.Distinct().Take(8));
                        if (errs.Count > 8) md.Details.Add($"... und {errs.Count - 8} weitere");
                    }
                    else if (names.Count == 0)
                    {
                        md.Health = ModHealth.Content; md.Summary = "Inhalt";
                    }
                    else
                    {
                        md.Health = ModHealth.Ok; md.Summary = "läuft";
                    }
                    if (md.Health != ModHealth.NotLoaded) foreach (var (n, why) in nlInfo) md.Details.Add($"{n}: {why}");
                }
                if (md.Hints.Count > 0 && md.Health is ModHealth.Ok or ModHealth.Content or ModHealth.NotStartedYet)
                {
                    md.Health = ModHealth.Warning;
                    md.Summary = md.Hints.Count == 1 ? "Hinweis" : $"{md.Hints.Count} Hinweise";
                }
            }

            int err = ByKey.Values.Count(x => x.Health == ModHealth.Error), nld = ByKey.Values.Count(x => x.Health == ModHealth.NotLoaded);
            if (BepLogTime == null && mods.Any(m => m.Kind == ModKind.BepInEx && m.Enabled))
                GlobalHints.Add("Noch kein BepInEx-Log: Starte das Spiel einmal, dann zeigt die Diagnose, welche Mods laufen.");
        }

        /// <summary>Kommt der Ordner (relativ zu BepInEx\) im Text als Pfad vor? Davor muss ein Trenner oder Textanfang stehen.</summary>
        private static bool ContainsDir(string text, string dir)
        {
            for (int i = text.IndexOf(dir, StringComparison.OrdinalIgnoreCase); i >= 0; i = text.IndexOf(dir, i + 1, StringComparison.OrdinalIgnoreCase))
                if (i == 0 || text[i - 1] is '\\' or '/' or ' ' or '(' or '\'' or '"') return true;
            return false;
        }

        private static string Translate(string why)
        {
            if (why.StartsWith("a newer version exists", StringComparison.OrdinalIgnoreCase)) return "doppelt installiert, eine andere Kopie wird geladen";
            if (why.Contains("missing dependencies")) return "es fehlen Mods, die es braucht: " + why.Substring(why.IndexOf(':') + 1).Trim();
            if (why.Contains("incompatible")) return "verträgt sich nicht mit: " + why.Substring(why.IndexOf(':') + 1).Trim();
            return why;
        }

        private static string FirstLine(string s)
        {
            int i = s.IndexOf('\n');
            s = i >= 0 ? s.Substring(0, i) : s;
            return s.Length > 300 ? s.Substring(0, 300) + " ..." : s;
        }

        private static List<string> ReadShared(string path)
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var sr = new StreamReader(fs);
            var list = new List<string>();
            string line;
            while ((line = sr.ReadLine()) != null) list.Add(line);
            return list;
        }

        private static IEnumerable<LogMsg> ReadLog(string path)
        {
            List<string> lines;
            try { lines = ReadShared(path); } catch { yield break; }
            LogMsg cur = null;
            foreach (string line in lines)
            {
                var m = LineRx.Match(line);
                if (m.Success)
                {
                    if (cur != null) yield return cur;
                    cur = new LogMsg { Level = m.Groups["lvl"].Value, Source = m.Groups["src"].Value.Trim(), Text = m.Groups["msg"].Value };
                }
                else if (cur != null && cur.Text.Length < 4000)
                {
                    cur.Text += "\n" + line;
                }
            }
            if (cur != null) yield return cur;
        }
    }
}
