using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ShopLoader.Manager.Core
{
    public enum ConfigValueKind { Bool, Choice, Number, Text }

    /// <summary>Ein Eintrag einer Einstellungsdatei (BepInEx .cfg oder ShopLoader config.json).</summary>
    public sealed class ConfigValue
    {
        public string Section { get; set; }
        public string Key { get; set; }
        public string Description { get; set; }
        public string Type { get; set; }
        public string Default { get; set; }
        public List<string> Choices { get; set; } = new List<string>();
        public string Range { get; set; }
        public string Value { get; set; }
        public string Original { get; set; }
        internal int Line { get; set; } = -1;
        public bool Changed => Value != Original;

        public ConfigValueKind Kind
        {
            get
            {
                if (string.Equals(Type, "Boolean", StringComparison.OrdinalIgnoreCase) || (Type == null && (Value == "true" || Value == "false"))) return ConfigValueKind.Bool;
                if (Choices.Count > 0) return ConfigValueKind.Choice;
                if (Type is "Int32" or "Int64" or "Single" or "Double" or "Byte" or "Int16" or "UInt32" or "Decimal" or "Number") return ConfigValueKind.Number;
                return ConfigValueKind.Text;
            }
        }
    }

    /// <summary>Liest und schreibt Einstellungsdateien, ohne Kommentare oder Reihenfolge zu verändern.</summary>
    public sealed class ConfigFile
    {
        public string Path { get; private set; }
        public string Title { get; private set; }
        public bool IsJson { get; private set; }
        public List<ConfigValue> Values { get; } = new List<ConfigValue>();
        private List<string> _lines = new List<string>();
        private JsonObject _json;

        /// <summary>Findet die Einstellungsdateien einer Mod.</summary>
        public static List<string> FindFor(InstalledMod mod, ModLibrary lib, List<PluginInfo> plugins)
        {
            var found = new List<string>();
            if (mod.Kind == ModKind.ShopLoader)
            {
                string p = System.IO.Path.Combine(lib.GameDir, "ShopLoader", "config", mod.Id ?? "-", "config.json");
                if (File.Exists(p)) found.Add(p);
                return found;
            }
            string cfgDir = System.IO.Path.Combine(lib.BepInExDir, "config");
            if (!Directory.Exists(cfgDir)) return found;
            foreach (var pl in plugins ?? new List<PluginInfo>())
            {
                string p = System.IO.Path.Combine(cfgDir, pl.Guid + ".cfg");
                if (File.Exists(p) && !found.Contains(p)) found.Add(p);
            }
            if (mod.Record != null)
                foreach (string rel in mod.Record.Files.Where(f => f.StartsWith("config/", StringComparison.OrdinalIgnoreCase) && f.EndsWith(".cfg", StringComparison.OrdinalIgnoreCase)))
                {
                    string p = System.IO.Path.Combine(lib.BepInExDir, rel.Replace('/', System.IO.Path.DirectorySeparatorChar));
                    if (File.Exists(p) && !found.Contains(p)) found.Add(p);
                }
            if (found.Count == 0)
            {
                // Rückfall: .cfg, deren Name den DLL-Namen enthält
                foreach (var dll in mod.Dlls(lib).Select(d => System.IO.Path.GetFileNameWithoutExtension(d)).Where(n => n.Length >= 4))
                    foreach (string p in Directory.GetFiles(cfgDir, "*.cfg"))
                        if (System.IO.Path.GetFileNameWithoutExtension(p).IndexOf(dll, StringComparison.OrdinalIgnoreCase) >= 0 && !found.Contains(p)) found.Add(p);
            }
            return found;
        }

        public static ConfigFile Load(string path)
        {
            var f = new ConfigFile { Path = path, Title = System.IO.Path.GetFileName(path) };
            if (path.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) f.LoadJson();
            else f.LoadCfg();
            return f;
        }

        private static List<string> ReadLines(string path)
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var sr = new StreamReader(fs, Encoding.UTF8);
            var list = new List<string>();
            string l;
            while ((l = sr.ReadLine()) != null) list.Add(l);
            return list;
        }

        private void LoadCfg()
        {
            _lines = ReadLines(Path);
            string section = "";
            var desc = new List<string>();
            string type = null, def = null, range = null;
            var choices = new List<string>();
            for (int i = 0; i < _lines.Count; i++)
            {
                string t = _lines[i].Trim();
                if (t.Length == 0) { desc.Clear(); type = def = range = null; choices = new List<string>(); continue; }
                if (t.StartsWith("[") && t.EndsWith("]")) { section = t.Substring(1, t.Length - 2); desc.Clear(); continue; }
                if (t.StartsWith("##")) { desc.Add(t.Substring(2).Trim()); continue; }
                if (t.StartsWith("#"))
                {
                    string c = t.Substring(1).Trim();
                    if (c.StartsWith("Setting type:")) type = c.Substring(13).Trim();
                    else if (c.StartsWith("Default value:")) def = c.Substring(14).Trim();
                    else if (c.StartsWith("Acceptable values:")) choices = c.Substring(18).Split(',').Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
                    else if (c.StartsWith("Acceptable value range:")) range = c.Substring(23).Trim();
                    continue;
                }
                int eq = t.IndexOf('=');
                if (eq <= 0) continue;
                string key = t.Substring(0, eq).Trim(), val = t.Substring(eq + 1).Trim();
                if (type == "Boolean") val = val.ToLowerInvariant();
                Values.Add(new ConfigValue
                {
                    Section = section, Key = key, Description = string.Join(" ", desc), Type = type, Default = def,
                    Choices = choices, Range = range, Value = val, Original = val, Line = i,
                });
                desc.Clear(); type = def = range = null; choices = new List<string>();
            }
        }

        private void LoadJson()
        {
            IsJson = true;
            Title = "config.json";
            _json = JsonNode.Parse(File.ReadAllText(Path)) as JsonObject ?? new JsonObject();
            foreach (var kv in _json)
            {
                if (kv.Value is JsonObject || kv.Value is JsonArray) continue;
                string val = kv.Value?.ToJsonString() ?? "null";
                string type = "Text";
                if (kv.Value is JsonValue jv)
                {
                    if (jv.TryGetValue<bool>(out _)) type = "Boolean";
                    else if (jv.TryGetValue<double>(out _)) type = "Number";
                    else if (jv.TryGetValue<string>(out var s)) val = s;
                }
                Values.Add(new ConfigValue { Section = "", Key = kv.Key, Type = type, Value = val, Original = val });
            }
        }

        /// <summary>Prüft einen Wert; gibt eine Fehlermeldung zurück oder null.</summary>
        public static string Validate(ConfigValue v)
        {
            if (v.Kind == ConfigValueKind.Number &&
                !double.TryParse(v.Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _))
                return $"\"{v.Key}\" muss eine Zahl sein (mit Punkt statt Komma, z. B. 1.5).";
            if (v.Kind == ConfigValueKind.Choice && v.Type != null && !v.Type.Contains("Flags") && !v.Choices.Contains(v.Value))
                return $"\"{v.Key}\": erlaubt sind {string.Join(", ", v.Choices)}.";
            return null;
        }

        public void Save()
        {
            var changed = Values.Where(v => v.Changed).ToList();
            if (changed.Count == 0) return;
            File.Copy(Path, Path + ".bak", true);
            if (IsJson)
            {
                foreach (var v in changed)
                {
                    _json[v.Key] = v.Type switch
                    {
                        "Boolean" => JsonValue.Create(v.Value == "true"),
                        "Number" => JsonValue.Create(double.Parse(v.Value, System.Globalization.CultureInfo.InvariantCulture)),
                        _ => JsonValue.Create(v.Value),
                    };
                }
                File.WriteAllText(Path, _json.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            }
            else
            {
                foreach (var v in changed) _lines[v.Line] = v.Key + " = " + v.Value;
                File.WriteAllText(Path, string.Join(Environment.NewLine, _lines) + Environment.NewLine, new UTF8Encoding(false));
            }
            foreach (var v in changed) v.Original = v.Value;
        }
    }
}
