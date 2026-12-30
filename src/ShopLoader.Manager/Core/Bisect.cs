using System;
using System.Collections.Generic;
using System.Linq;

namespace ShopLoader.Manager.Core
{
    /// <summary>Gespeicherter Stand einer Fehlersuche (überlebt einen Neustart des Managers).</summary>
    public sealed class BisectState
    {
        /// <summary>Mods, die vor der Fehlersuche an waren (werden am Ende wiederhergestellt).</summary>
        public List<string> OriginalOn { get; set; } = new List<string>();
        /// <summary>Verdächtige Gruppen (Mods, die voneinander abhängen, bleiben zusammen).</summary>
        public List<List<string>> Suspects { get; set; } = new List<List<string>>();
        /// <summary>Gruppen, die in dieser Runde ausgeschaltet sind.</summary>
        public List<List<string>> Off { get; set; } = new List<List<string>>();
        public int Round { get; set; }
        /// <summary>Gefundene Gruppe, wenn die Suche fertig ist.</summary>
        public List<string> Culprit { get; set; }
    }

    /// <summary>
    /// Fehlersuche durch Halbieren: Die Hälfte der verdächtigen Mods wird ausgeschaltet, der Nutzer spielt und sagt,
    /// ob das Problem noch da ist. Nach wenigen Runden bleibt eine Mod (oder eine Gruppe abhängiger Mods) übrig.
    /// </summary>
    public static class Bisect
    {
        /// <summary>Fasst Mods zu Gruppen zusammen, die nur gemeinsam funktionieren (harte Abhängigkeiten).</summary>
        public static List<List<string>> Groups(List<InstalledMod> on, Dictionary<string, List<PluginInfo>> plugins)
        {
            var parent = on.ToDictionary(m => m.Key, m => m.Key);
            string Find(string k) { while (parent[k] != k) k = parent[k] = parent[parent[k]]; return k; }
            var byGuid = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var m in on)
                foreach (var p in plugins.TryGetValue(m.Key, out var l) ? l : new List<PluginInfo>())
                    byGuid[p.Guid] = m.Key;
            foreach (var m in on)
                foreach (var p in plugins.TryGetValue(m.Key, out var l) ? l : new List<PluginInfo>())
                    foreach (var req in p.Requires)
                        if (byGuid.TryGetValue(req, out var other)) parent[Find(m.Key)] = Find(other);
            return on.GroupBy(m => Find(m.Key)).Select(g => g.Select(m => m.Key).ToList()).ToList();
        }

        public static BisectState Start(List<InstalledMod> mods, Dictionary<string, List<PluginInfo>> plugins)
        {
            var on = mods.Where(m => m.Enabled).ToList();
            if (on.Count < 2) throw new InvalidOperationException("Für die Fehlersuche müssen mindestens zwei Mods eingeschaltet sein.");
            var st = new BisectState { OriginalOn = on.Select(m => m.Key).ToList(), Suspects = Groups(on, plugins) };
            if (st.Suspects.Count < 2) throw new InvalidOperationException("Alle eingeschalteten Mods hängen voneinander ab, da gibt es nichts zu halbieren.");
            NextRound(st);
            return st;
        }

        private static void NextRound(BisectState st)
        {
            st.Round++;
            // ungefähr die Hälfte der Mods (nicht der Gruppen) ausschalten
            int total = st.Suspects.Sum(g => g.Count), acc = 0;
            st.Off = new List<List<string>>();
            foreach (var g in st.Suspects.OrderByDescending(g => g.Count))
            {
                if (acc >= total / 2 && st.Off.Count > 0) break;
                if (st.Off.Count == st.Suspects.Count - 1) break;
                st.Off.Add(g);
                acc += g.Count;
            }
        }

        /// <summary>Welche Mods in der aktuellen Runde an sein sollen.</summary>
        public static HashSet<string> WantedOn(BisectState st)
        {
            var off = new HashSet<string>(st.Off.SelectMany(g => g));
            return new HashSet<string>(st.OriginalOn.Where(k => !off.Contains(k)));
        }

        /// <summary>Antwort des Nutzers nach dem Spielen. true = Problem ist noch da.</summary>
        public static void Answer(BisectState st, bool stillThere)
        {
            var offKeys = new HashSet<string>(st.Off.SelectMany(g => g));
            st.Suspects = stillThere
                ? st.Suspects.Where(g => !offKeys.Contains(g[0])).ToList()   // liegt bei den eingeschalteten
                : st.Off;                                                     // lag bei den ausgeschalteten
            if (st.Suspects.Count <= 1)
            {
                st.Culprit = st.Suspects.FirstOrDefault() ?? new List<string>();
                st.Off = new List<List<string>>();
                return;
            }
            NextRound(st);
        }

        public static int RoundsLeft(BisectState st) => st.Culprit != null ? 0 : (int)Math.Ceiling(Math.Log2(Math.Max(1, st.Suspects.Count)));
    }
}
