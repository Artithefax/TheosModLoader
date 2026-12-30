using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ShopLoader.Manager.Core
{
    /// <summary>Was in einem Spielstand steht: Ladenname, Tag, Level, Geld. So zeigt es auch das Spiel beim Laden an.</summary>
    public sealed class SaveInfo
    {
        public string Shop { get; set; }
        public int Day { get; set; }
        public int Level { get; set; }
        public double Money { get; set; }

        public string Text => $"Tag {Day}  ·  Level {Level}  ·  {Money.ToString("N0", CultureInfo.GetCultureInfo("de-DE"))} $";

        /// <summary>Liest die Werte aus dem JSON des Spiels, ohne die ~8 MB ganz zu zerlegen. null = nicht erkannt.</summary>
        public static SaveInfo Parse(string json)
        {
            string day = Last(json, "m_CurrentDay"), level = Last(json, "m_ShopLevel");
            if (!int.TryParse(day, out int d) || !int.TryParse(level, out int l)) return null;
            double.TryParse(Last(json, "m_CoinAmountDouble") ?? Last(json, "m_CoinAmount"), NumberStyles.Float, CultureInfo.InvariantCulture, out double money);
            string name = null;
            string raw = Last(json, "m_PlayerName");
            if (raw != null && raw.StartsWith("\"")) try { name = JsonSerializer.Deserialize<string>(raw); } catch (JsonException) { }
            return new SaveInfo { Shop = name, Day = d + 1, Level = l + 1, Money = money };
        }

        private static readonly Regex ValueRx = new Regex("\\G\\s*(\"(?:[^\"\\\\]|\\\\.)*\"|[-+0-9.eE]+)");

        private static string Last(string json, string key)
        {
            int i = json.LastIndexOf("\"" + key + "\":", StringComparison.Ordinal);
            if (i < 0) return null;
            var m = ValueRx.Match(json, i + key.Length + 3);
            return m.Success ? m.Groups[1].Value : null;
        }

        private static string FileName(int slot) => $"savedGames_Release{slot}.json";

        public static SaveInfo FromDir(string dir, int slot)
        {
            string p = Path.Combine(dir, FileName(slot));
            if (!File.Exists(p)) return null;
            using var fs = new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var r = new StreamReader(fs, Encoding.UTF8);
            return Parse(r.ReadToEnd());
        }

        public static Dictionary<int, SaveInfo> FromBackup(SaveBackups.Backup b)
        {
            var result = new Dictionary<int, SaveInfo>();
            if (!b.IsZip)
            {
                foreach (int s in b.Slots) if (FromDir(b.Path, s) is SaveInfo i) result[s] = i;
                return result;
            }
            using var z = ZipFile.OpenRead(b.Path);
            foreach (int s in b.Slots)
            {
                var e = z.GetEntry(FileName(s));
                if (e == null) continue;
                using var r = new StreamReader(e.Open(), Encoding.UTF8);
                if (Parse(r.ReadToEnd()) is SaveInfo i) result[s] = i;
            }
            return result;
        }
    }

    /// <summary>Merkt sich die gelesenen Werte je Sicherung, denn eine Sicherung ändert sich nie.</summary>
    public sealed class SaveInfoCache
    {
        private static string FilePath => Path.Combine(Settings.Dir, "save-infos.json");
        private readonly Dictionary<string, Dictionary<int, SaveInfo>> _map;
        private bool _dirty;

        public SaveInfoCache()
        {
            try { _map = JsonSerializer.Deserialize<Dictionary<string, Dictionary<int, SaveInfo>>>(File.ReadAllText(FilePath)); }
            catch { /* fehlt oder kaputt: neu aufbauen */ }
            _map ??= new Dictionary<string, Dictionary<int, SaveInfo>>();
        }

        private static string Key(SaveBackups.Backup b) => b.Time.ToString("s") + "|" + b.Bytes;

        public Dictionary<int, SaveInfo> Get(SaveBackups.Backup b)
        {
            string key = Key(b);
            lock (_map) if (_map.TryGetValue(key, out var hit)) return hit;
            var read = SaveInfo.FromBackup(b);
            lock (_map) { _map[key] = read; _dirty = true; }
            return read;
        }

        public void Save(IEnumerable<SaveBackups.Backup> existing)
        {
            lock (_map)
            {
                var keys = new HashSet<string>(existing.Select(Key));
                foreach (string k in _map.Keys.Where(k => !keys.Contains(k)).ToList()) { _map.Remove(k); _dirty = true; }
                if (!_dirty) return;
                Directory.CreateDirectory(Settings.Dir);
                File.WriteAllText(FilePath, JsonSerializer.Serialize(_map));
                _dirty = false;
            }
        }
    }
}
